using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.Helpers;

namespace GammonX.DynamoDb.Repository;

public sealed partial class SessionRepository
{
    private const string ExpiredDeadlineCondition = "Generation = :generation AND ExpiresAt <= :now";

    private const string ClaimedExpiryCondition = ExpiredDeadlineCondition + " AND ExpiryClaimId = :claim";

    private sealed record Presence(Guid Generation, bool Connected);

    private readonly record struct Obligation(TurnDeadlineAction Action, Guid? GameId = null, int? TurnNumber = null);

    private async Task<DistSessionResult> ReadDeadlinesAsync(Guid matchId, CancellationToken token)
    {
        var registrations = await ReadRegistrationsAsync(matchId, token);
        var deadlines = registrations.Select(ToDeadline).ToArray();
        return new(CacheOperationOutcome.Ok, Deadlines: deadlines);
    }

    private static SessionTurnDeadline ToDeadline(TurnRegistrationItem item)
    {
        return new(item.MatchId, item.PlayerId, item.Generation, Enum.Parse<TurnDeadlineAction>(item.Action),
            item.WarnAt, item.ExpiresAt, item.WarningSent, item.GameId, item.TurnNumber);
    }

    private async Task<TurnRegistrationItem[]> ReadRegistrationsAsync(Guid matchId, CancellationToken token)
    {
        // Turn registrations share the match partition; the sort-key prefix excludes other match records.
        var query = new QueryRequest
        {
            TableName = _table,
            ConsistentRead = true,
            KeyConditionExpression = $"{KeyAttributes.PK} = :match AND begins_with({KeyAttributes.SK}, :prefix)",
            ExpressionAttributeValues = new()
            {
                [":match"] = new(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.MatchPartitionFormat, matchId)),
                [":prefix"] = new(CacheKeyFactory.TurnPrefix)
            }
        };
        var result = await db.QueryAsync(query, token);
        var factory = ItemFactoryCreator.Create<TurnRegistrationItem>();
        return result.Items?.Select(factory.CreateItem).ToArray() ?? [];
    }

    private async Task<(Dictionary<string, AttributeValue> Key, AttributeValue? Stamp, Dictionary<Guid, Presence> Players)> ReadPresenceAsync(
        Guid matchId, CancellationToken token)
    {
        var key = CacheKeyFactory.TurnPresenceKey(matchId);
        var presenceRequest = new GetItemRequest { TableName = _table, Key = key, ConsistentRead = true };
        var row = (await db.GetItemAsync(presenceRequest, token)).Item;
        var stamp = row?.GetValueOrDefault("Stamp");
        var players = stamp == null ? new Dictionary<Guid, Presence>() : JsonSerializer.Deserialize<Dictionary<Guid, Presence>>(row!["Connections"].S)!;
        return (key, stamp, players);
    }

    private async Task<bool> ReconcileDeadlinesAsync(DistSessionCommand command, LobbyItem? lobby, SessionState? previous, bool retiring,
        List<TransactWriteItem> writes, CancellationToken token)
    {
        var (key, stamp, players) = await ReadPresenceAsync(command.Id, token);
        var condition = stamp == null ? Absent : "Stamp = :stamp";
        var values = stamp == null ? null : new Dictionary<string, AttributeValue> { [":stamp"] = stamp };
        var registrations = await ReadRegistrationsAsync(command.Id, token);
        var now = clock.GetUtcNow();
        var state = command.State ?? previous;
        if (command.Deadline is { } fence)
        {
            var deadline = registrations.SingleOrDefault(item => item.PlayerId == fence.PlayerId && item.Generation == fence.Generation);
            if (deadline == null || deadline.ExpiryClaimId != fence.ExpiryClaimId || deadline.ExpiresAt > now || !StillOwes(deadline, lobby, previous, players))
            {
                return false;
            }

            var action = Enum.Parse<TurnDeadlineAction>(deadline.Action);
            if (action == TurnDeadlineAction.Reconnect)
            {
                if (!CanResolveAbsence(command, lobby, previous, players, registrations, now))
                {
                    return false;
                }
            }
            else
            {
                var abandonLobby = action is TurnDeadlineAction.Join or TurnDeadlineAction.StartMatch;
                if (abandonLobby != command.UnstartedOnly || (!abandonLobby && command.State == null))
                {
                    return false;
                }
            }
        }

        // Every writer that changes the registrations advances or deletes the stamp. This also fences reads of absent rows.
        if (retiring)
        {
            // Delete the presence snapshot and every known/current deadline; the stamp condition fences concurrent writers.
            var presenceDelete = Delete(key, condition);
            presenceDelete.Delete.ExpressionAttributeValues = values;
            writes.Add(presenceDelete);
            foreach (var player in Humans(lobby, state).Union(registrations.Select(item => item.PlayerId)))
            {
                writes.Add(DeleteDeadline(command, player, now));
            }

            return true;
        }

        var changed = false;
        if (command.Presence is { } update)
        {
            // A disconnect must belong to the currently observed connection; a reconnect may establish a new generation.
            if (!update.Connected && (!players.TryGetValue(update.PlayerId, out var current) || current.Generation != update.ConnectionGeneration))
            {
                return false;
            }

            // A connect can arrive after a newer connection of the same player, for example a delayed request from a
            // replaced socket. Accepting it would make the newer socket's disconnect look stale.
            var staleConnect = update.Connected && players.TryGetValue(update.PlayerId, out var recorded) &&
                ConnectedAt(update.ConnectionGeneration) < ConnectedAt(recorded.Generation);
            if (staleConnect)
            {
                return false;
            }

            // An absence whose grace period has ended cannot be rescued; a game server resolves it instead.
            var expiredAbsence = update.Connected && registrations.Any(item => item.PlayerId == update.PlayerId &&
                item.Action == nameof(TurnDeadlineAction.Reconnect) && item.ExpiresAt <= now);
            if (expiredAbsence)
            {
                return false;
            }

            var connection = new Presence(update.ConnectionGeneration, update.Connected);
            players[update.PlayerId] = connection;
            changed = true;
        }

        var paused = players.Values.Any(presence => !presence.Connected);
        // Both players accepted but have no opening die after the hub discards a tie.
        var tiedOpening = command.State is { StartedAt: null, First.NextGameAccepted: true, Second.NextGameAccepted: true } &&
            command.State.Player1!.StartDiceRoll == null && command.State.Player2!.StartDiceRoll == null;
        var mode = state?.Modus ?? lobby?.Mode ?? MatchModus.Unknown;
        var existing = registrations.ToDictionary(item => item.PlayerId);
        foreach (var player in Humans(lobby, state))
        {
            // A disconnected player owes a reconnect, so any game server can resolve the absence once its grace ends.
            var absent = players.TryGetValue(player, out var presence) && !presence.Connected;
            var obligation = absent ? new Obligation(TurnDeadlineAction.Reconnect) :
                paused ? null : GetObligation(lobby, state, player, presence != null);
            // Remove this player's current record from the leftovers; unmatched leftovers are stale registrations.
            existing.Remove(player, out var registration);
            if (obligation is { Action: TurnDeadlineAction.Reconnect })
            {
                // Keep the window from the disconnect; later commits must not extend the absence.
                if (registration?.Action == nameof(TurnDeadlineAction.Reconnect))
                {
                    // An expired absence is only consumed by the transaction that resolves it.
                    if (command.Deadline?.PlayerId == player)
                    {
                        return false;
                    }
                    continue;
                }

                writes.Add(Put(AbsenceRegistration(command, player, now), null));
                changed = true;
            }
            else if (obligation is { } owed)
            {
                var action = owed.Action.ToString();
                var replace = tiedOpening || command.Presence is { Connected: true } connection &&
                    (owed.Action != TurnDeadlineAction.Join || connection.PlayerId == player);
                // Keep an unchanged obligation's original deadline unless this event explicitly requires a fresh window.
                if (!replace && registration?.Action == action && registration.GameId == owed.GameId && registration.TurnNumber == owed.TurnNumber)
                {
                    // A timeout must consume its obligation in the same transaction as the state change.
                    if (command.Deadline?.PlayerId == player)
                    {
                        return false;
                    }
                    continue;
                }

                var duration = TurnDeadlineRules.Duration(owed.Action, mode);
                // Warn halfway through the action window and expire at its end.
                var item = new TurnRegistrationItem(command.Id, player, Guid.NewGuid(), action, now + duration / 2,
                    now + duration, false, owed.GameId, owed.TurnNumber);
                var write = Put(item, null);
                if (command.Deadline is { } timeout && timeout.PlayerId == player)
                {
                    write.Put.ConditionExpression = ClaimedExpiryCondition;
                    write.Put.ExpressionAttributeValues = ExpiredDeadlineValues(timeout, now);
                }
                writes.Add(write);
                changed = true;
            }
            else if (registration != null)
            {
                writes.Add(DeleteDeadline(command, player, now));
                changed = true;
            }
        }

        // Any registrations left over belong to players no longer holding an obligation.
        foreach (var player in existing.Keys)
        {
            writes.Add(DeleteDeadline(command, player, now));
            changed = true;
        }

        if (changed)
        {
            // Persist connection state and advance the stamp atomically with deadline writes.
            key["Stamp"] = new(Guid.NewGuid().ToString("D"));
            key["Connections"] = new(JsonSerializer.Serialize(players));
            writes.Add(new() { Put = new() { TableName = _table, Item = key, ConditionExpression = condition, ExpressionAttributeValues = values } });
        }
        else
        {
            // Even a no-op must fence the stamp read against a concurrent deadline or presence update.
            writes.Add(Check(key, condition, values));
        }

        return true;
    }

    private TransactWriteItem DeleteDeadline(DistSessionCommand command, Guid player, DateTimeOffset now)
    {
        var key = CacheKeyFactory.TurnKey(command.Id, player);
        if (command.Deadline is { } fence && fence.PlayerId == player)
        {
            var write = Delete(key, ClaimedExpiryCondition);
            write.Delete.ExpressionAttributeValues = ExpiredDeadlineValues(fence, now);
            return write;
        }

        return Delete(key, null);
    }

    private static Dictionary<string, AttributeValue> ExpiredDeadlineValues(SessionDeadlineFence fence, DateTimeOffset now)
    {
        return new()
        {
            [":generation"] = new(fence.Generation.ToString("D")),
            [":claim"] = new(fence.ExpiryClaimId!.Value.ToString("D")),
            [":now"] = new(DateTimeHelper.FormatUtc(now.UtcDateTime))
        };
    }

    private static long ConnectedAt(Guid generation)
    {
        // Generations are version 7 GUIDs; their first 48 bits are the Unix time in milliseconds of the connect.
        Span<byte> bytes = stackalloc byte[16];
        generation.TryWriteBytes(bytes, bigEndian: true, out _);
        return (long)(BinaryPrimitives.ReadUInt64BigEndian(bytes) >> 16);
    }

    private static TurnRegistrationItem AbsenceRegistration(DistSessionCommand command, Guid player, DateTimeOffset now)
    {
        // The disconnect itself supplies the player's remaining grace; other writers fall back to the full period.
        var grace = command.Presence is { Connected: false } closing && closing.PlayerId == player
            ? closing.GracePeriod ?? TurnDeadlineRules.DisconnectGrace
            : TurnDeadlineRules.DisconnectGrace;
        var expiresAt = now + grace;
        // A disconnected player cannot receive a warning, so the registration is indexed at its expiry right away.
        return new TurnRegistrationItem(command.Id, player, Guid.NewGuid(), nameof(TurnDeadlineAction.Reconnect),
            expiresAt, expiresAt, true, null, null);
    }

    private static bool CanResolveAbsence(DistSessionCommand command, LobbyItem? lobby, SessionState? previous,
        Dictionary<Guid, Presence> players, TurnRegistrationItem[] registrations, DateTimeOffset now)
    {
        // An unstarted lobby or session is abandoned; a started match must end, either with a result or without one.
        var unstarted = previous?.StartedAt == null;
        if (command.UnstartedOnly != unstarted)
        {
            return false;
        }

        // Presence can change between claiming the expiry and loading the session.
        var peerAbsence = registrations.SingleOrDefault(item => item.PlayerId != command.Deadline!.PlayerId &&
            item.Action == nameof(TurnDeadlineAction.Reconnect));
        if (peerAbsence?.ExpiresAt > now)
        {
            return false;
        }

        if (unstarted)
        {
            return true;
        }

        if (command.State != null)
        {
            return peerAbsence == null && command.State.EndedAt != null;
        }

        // Removing a started match without a result requires two human players whose absences have both expired.
        // Against a bot, the absent player resigns instead.
        var humans = Humans(lobby, previous).ToArray();
        return humans.Length > 1 && humans.All(player =>
            players.TryGetValue(player, out var presence) && !presence.Connected &&
            registrations.Any(item => item.PlayerId == player && item.Action == nameof(TurnDeadlineAction.Reconnect) && item.ExpiresAt <= now));
    }

    private static bool StillOwes(TurnRegistrationItem item, LobbyItem? lobby, SessionState? state, Dictionary<Guid, Presence> players)
    {
        if (state?.EndedAt != null || !Humans(lobby, state).Contains(item.PlayerId))
        {
            return false;
        }

        if (item.Action == nameof(TurnDeadlineAction.Reconnect))
        {
            return players.TryGetValue(item.PlayerId, out var presence) && !presence.Connected;
        }

        if (players.Values.Any(presence => !presence.Connected))
        {
            return false;
        }

        var obligation = GetObligation(lobby, state, item.PlayerId, players.ContainsKey(item.PlayerId));
        return obligation is { } owed && owed.Action.ToString() == item.Action && owed.GameId == item.GameId && owed.TurnNumber == item.TurnNumber;
    }

    private static Obligation? GetObligation(LobbyItem? lobby, SessionState? state, Guid player, bool connected)
    {
        var seat = state?.Player1?.Id == player ? state.First : state?.Player2?.Id == player ? state.Second : null;
        if (seat == null)
        {
            // A waiting lobby grants a join deadline when the participant connects, before they occupy a seat.
            return lobby != null && connected ? new(TurnDeadlineAction.Join) : null;
        }

        if (state!.StartedAt == null)
        {
            var bothJoined = state.Player1!.Id != Guid.Empty && state.Player2!.Id != Guid.Empty;
            // A tie clears both dice, so every player without a die owes the next roll.
            var owesRoll = (state.Player1.Id == player ? state.Player1.StartDiceRoll : state.Player2!.StartDiceRoll) == null;
            return bothJoined && owesRoll ? new(TurnDeadlineAction.StartMatch) : null;
        }

        var game = state.Games[^1];
        if (game.Phase == GamePhase.GameOver)
        {
            // After a game ends, only players who have not accepted another game remain obligated.
            return seat.NextGameAccepted ? null : new(TurnDeadlineAction.AcceptNextGame, game.Id);
        }

        // During play, the active player must act or answer the current cube offer.
        var action = state.CubeOffer.HasValue ? TurnDeadlineAction.RespondToCube : TurnDeadlineAction.PlayTurn;
        return game.ActiveTurn == player ? new(action, game.Id, game.TurnNumber) : null;
    }
}
