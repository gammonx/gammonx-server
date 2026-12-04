using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.Helpers;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository;

/// <inheritdoc />
public sealed partial class SessionRepository(
    IDynamoDbRepository repository, 
    IAmazonDynamoDB db, 
    IOptions<DynamoDbOptions> options,
    LobbyRepository lobbies,
    TimeProvider clock)
    : ICacheRepository
{
    private readonly string _table = options.Value.DYNAMODB_CACHE_TABLENAME;
    
    private const int MaxPayloadBytes = 256 * 1024;
    private const string Absent = "attribute_not_exists(PK)";
    private const string Exists = "attribute_exists(PK)";

    private static readonly TimeSpan PublicationClaimDuration = TimeSpan.FromMinutes(1);

    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync<TCommand, TResult>(
        string operation, 
        Guid? actor, 
        TCommand command, 
        CancellationToken token)
        where TResult : DistResultBase
    {
        var sessionCommand = command as DistSessionCommand;
        ArgumentNullException.ThrowIfNull(sessionCommand, nameof(command));

        // These operations are keyed by a global counter or publication cursor rather than a match id.
        if (operation == SessionCommands.Count)
        {
            var itemCount = await CountSessionsAsync(token);
            return (TResult)(new DistSessionResult(CacheOperationOutcome.Ok, Count: itemCount) as DistResultBase);
        }
        
        if (operation == SessionCommands.Results)
        {
            return (TResult)(DistResultBase)await ReadPublicationsAsync(sessionCommand.Id, token);
        }

        if (operation == SessionCommands.DueDeadlines)
        {
            return (TResult)(DistResultBase)await ReadDueDeadlinesAsync(sessionCommand, token);
        }

        // All remaining operations address one match or participant.
        if (sessionCommand.Id == Guid.Empty)
        {
            return (TResult)(DistResultBase)new DistSessionResult(CacheOperationOutcome.Invalid);
        }

        var result = operation switch
        {
            SessionCommands.Player => await ReadPlayerAsync(sessionCommand.Id, token),
            SessionCommands.ReadHistory or SessionCommands.WriteHistory => await HistoryAsync(operation, sessionCommand, token),
            SessionCommands.Read => await ReadAsync(sessionCommand, token),
            SessionCommands.ReadMutation => await ReadMutationAsync(sessionCommand, null, token),
            SessionCommands.ReadDeadlines => await ReadDeadlinesAsync(sessionCommand.Id, token),
            SessionCommands.ClaimExpiry => await ClaimExpiryAsync(sessionCommand, token),
            SessionCommands.ReleaseExpiry => await ReleaseExpiryAsync(sessionCommand, token),
            SessionCommands.ClaimWarning => await ClaimWarningAsync(sessionCommand, token),
            SessionCommands.RecordWarning => await RecordWarningAsync(sessionCommand, token),
            SessionCommands.ClaimResult => await ClaimPublicationAsync(sessionCommand.Id, token),
            SessionCommands.AcknowledgeResult => await AcknowledgeAsync(sessionCommand.Id, token),
            SessionCommands.Commit or SessionCommands.Remove or SessionCommands.UpdatePresence => await MutateAsync(operation, sessionCommand, token),
            _ => new DistSessionResult(CacheOperationOutcome.Invalid)
        };
        return (TResult)(DistResultBase)result;
    }

    private async Task<DistSessionResult> ReadPlayerAsync(Guid player, CancellationToken token)
    {
        var matches = await db.QueryAsync(new QueryRequest
        {
            TableName = _table, ConsistentRead = true, Limit = 1,
            KeyConditionExpression = $"{KeyAttributes.PK} = :player",
            ExpressionAttributeValues = new() { [":player"] = new(CacheKeyFactory.SessionPlayerPartition(player)) }
        }, token);
        
        return matches.Items?.FirstOrDefault() is { } row
            ? new(CacheOperationOutcome.Ok, MatchId: Guid.Parse(row[KeyAttributes.SK].S))
            : new(CacheOperationOutcome.Missing);
    }

    private async Task<DistSessionResult> ReadAsync(DistSessionCommand command, CancellationToken token)
    {
        var revision = command.Revision;
        if (revision == 0)
        {
            // Revision zero means "current": resolve the mutable head, then read its immutable snapshot.
            var head = await repository.ReadAsync<MatchSessionHeadItem>(command.Id, CacheKeyFactory.SessionSortKey, token);
            revision = head?.CurrentRevision ?? 0;
            if (revision <= 0)
            {
                return new(CacheOperationOutcome.Missing, Revision: LogicalRevision(revision));
            }

            var state = await ReadRevisionAsync(command.Id, revision, token);
            return new(CacheOperationOutcome.Ok, Revision: revision, State: state ?? throw new InvalidDataException("Missing committed session revision."));
        }

        // A nonzero revision addresses a historical immutable snapshot directly.
        var snapshot = await ReadRevisionAsync(command.Id, revision, token);
        return snapshot == null ? new(CacheOperationOutcome.Missing) : new(CacheOperationOutcome.Ok, Revision: revision, State: snapshot);
    }

    private async Task<DistSessionResult> MutateAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        var committing = operation == SessionCommands.Commit;
        var updatingPresence = operation == SessionCommands.UpdatePresence;
        var state = command.State;
        // Validate fields according to mutation kind: commits carry state, removals own removal options,
        // and presence updates carry only a valid participant/generation pair.
        if (command.RequestId == Guid.Empty || command.Revision < 0 || updatingPresence != (command.Presence != null) ||
            (committing ? !ValidState(command.Id, state) : state != null) ||
            (operation != SessionCommands.Remove && command.UnstartedOnly) ||
            (command.ExpiredAtUtc.HasValue && !command.UnstartedOnly) ||
            (updatingPresence && (command.Deadline != null || command.Presence!.PlayerId == Guid.Empty ||
                command.Presence.ConnectionGeneration.Version != 7 || !ValidGracePeriod(command.Presence))) ||
            (command.Deadline is { } fence && (fence.PlayerId == Guid.Empty || fence.Generation == Guid.Empty ||
                !fence.ExpiryClaimId.HasValue || fence.ExpiryClaimId == Guid.Empty)))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        // Reject oversized snapshots before entering the optimistic-concurrency retry loop.
        var bytes = state == null ? null : JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web);
        if (bytes?.Length > MaxPayloadBytes)
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, command }, JsonSerializerOptions.Web)));

        for (var attempt = 0; ; attempt++)
        {
            // Return the result of an earlier identical request, or reject reuse of its id with a different payload.
            var receipt = await ReadMutationAsync(command, fingerprint, token);
            if (receipt.Outcome != CacheOperationOutcome.Missing)
            {
                return receipt;
            }

            var head = await repository.ReadAsync<MatchSessionHeadItem>(command.Id, CacheKeyFactory.SessionSortKey, token);
            var storedRevision = head?.CurrentRevision ?? 0;
            var observed = LogicalRevision(storedRevision);
            // Commits/removals must match the logical revision. Presence updates leave the revision unchanged,
            // but still reject a retired head.
            if ((!updatingPresence && command.Revision != observed) || storedRevision < 0)
            {
                return await ConflictOrReplayAsync(command, fingerprint, observed, token);
            }

            var previous = storedRevision == 0 ? null : await ReadRevisionAsync(command.Id, storedRevision, token)
                ?? throw new InvalidDataException("Missing committed session revision.");
            var lobby = previous?.StartedAt == null
                ? await repository.ReadAsync<LobbyItem>(command.Id, CacheKeyFactory.LobbySortKey, token)
                : null;
            var writes = new List<TransactWriteItem>();
            // Items without an explicit delete path carry a TTL so the cache table cannot grow without bound.
            var now = clock.GetUtcNow();
            var next = updatingPresence ? observed : checked(observed + 1);
            var terminal = state?.EndedAt != null;
            var retiring = terminal || operation == SessionCommands.Remove;

            if (committing)
            {
                // Validate the state transition before staging its snapshot or any related lobby/index updates.
                if (!CanCommit(previous, state!, lobby))
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }

                // Every referenced history page must already be durable before its snapshot can commit.
                foreach (var hash in state!.Games.Select(game => game.HistoryHead).OfType<string>().Distinct())
                {
                    if (await ReadChunkAsync(command.Id, hash, token) == null)
                    {
                        return new(CacheOperationOutcome.Missing);
                    }
                }

                if (lobby != null)
                {
                    var key = Key(lobby.PK, lobby.SK);
                    // A lobby-backed session must still own all human reservations. Starting consumes the lobby;
                    // an unstarted update instead checks that it remains present.
                    foreach (var player in Humans(lobby, null))
                    {
                        var reservation = await repository.ReadAsync<PlayerParticipationItem>(player, CacheKeyFactory.ParticipationSortKey, token);
                        if (reservation?.MatchId != command.Id)
                        {
                            return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                        }

                        writes.Add(new() { ConditionCheck = new()
                        {
                            TableName = _table, Key = Key(reservation.PK, reservation.SK), ConditionExpression = "MatchId = :match",
                            ExpressionAttributeValues = new() { [":match"] = new(command.Id.ToString("D")) }
                        } });
                    }

                    if (state.StartedAt != null)
                    {
                        writes.Add(Delete(key, Exists));
                    }
                    else
                    {
                        writes.Add(new() { ConditionCheck = new() { TableName = _table, Key = key, ConditionExpression = Exists } });
                    }
                }

                var revisionItem = new MatchSessionRevisionItem(command.Id, next, Convert.ToBase64String(bytes!));
                writes.Add(Put(revisionItem, Absent).ExpireAfter(now, CacheRetention.Sessions));
                // Publish only a newly completed game round or a terminal match, in the same transaction as its snapshot.
                var gameRound = CompletedGameRound(previous, state);
                if (gameRound != 0 || terminal)
                {
                    var publication = new TerminalSessionResult(command.RequestId, command.Id, next, gameRound, terminal);
                    var item = PublicationKey(publication.Id);
                    item["Publication"] = new(JsonSerializer.Serialize(publication, JsonSerializerOptions.Web));
                    writes.Add(new() { Put = new() { TableName = _table, Item = item, ConditionExpression = Absent } });
                }
            }
            else if (retiring)
            {
                // Removal requires an existing session/lobby. UnstartedOnly requires an unstarted lobby, and a supplied
                // expiry cutoff must be past both the cutoff and the current clock.
                if ((previous == null && lobby == null) ||
                    (command.UnstartedOnly && (lobby == null || previous?.StartedAt != null)) ||
                    (command.ExpiredAtUtc is { } cutoff && (lobby!.ExpiresAt.UtcDateTime > cutoff || lobby.ExpiresAt > clock.GetUtcNow())))
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }

                if (lobby != null)
                {
                    writes.Add(Delete(Key(lobby.PK, lobby.SK), Exists));
                }
            }
            else
            {
                // Presence changes are limited to human participants; reconnecting to a lobby after its deadline is rejected.
                var presence = command.Presence!;
                if (!Humans(lobby, previous).Contains(presence.PlayerId) ||
                    (lobby != null && presence.Connected && lobby.ExpiresAt <= clock.GetUtcNow()))
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }

                if (lobby != null)
                {
                    writes.Add(Check(CacheKeyFactory.MatchKey(command.Id, CacheKeyFactory.LobbySortKey), Exists));
                }
            }

            if (retiring)
            {
                // Retiring releases every human reservation before fencing the session head as retired.
                foreach (var player in Humans(lobby, previous ?? state))
                {
                    await lobbies.ReleaseAsync(new(player, OtherId: command.Id), writes, token);
                }
            }

            // Reconcile deadlines from the resulting state in this transaction; a stale connection generation or
            // invalid deadline fence turns the whole mutation into a conflict.
            if (!await ReconcileDeadlinesAsync(command, lobby, previous, retiring, writes, token))
            {
                return await ConflictOrReplayAsync(command, fingerprint, observed, token);
            }

            // A retired head fences all later writes for this lobby, including leases from before its first join.
            var nextHead = retiring ? -next : next;
            var headCondition = head == null ? Absent : "CurrentRevision = :previous";
            var headValues = head == null ? null : new Dictionary<string, AttributeValue> { [":previous"] = Number(storedRevision) };
            if (updatingPresence)
            {
                // Presence changes do not advance the session revision, but verify the head stayed unchanged.
                writes.Add(Check(CacheKeyFactory.MatchKey(command.Id, CacheKeyFactory.SessionSortKey), headCondition, headValues));
            }
            else
            {
                // A negative head marks retirement; ordinary commits advance it and update player/count indexes.
                // A retired head keeps fencing late writes until it expires with the rest of the session.
                var headWrite = Put(new MatchSessionHeadItem(command.Id, nextHead), headCondition).ExpireAfter(now, CacheRetention.Sessions);
                headWrite.Put.ExpressionAttributeValues = headValues;
                writes.Add(headWrite);
                IndexChanges(writes, command.Id, previous, terminal ? null : state);
            }
            var committed = LogicalRevision(nextHead);
            var mutation = MutationKey(command);
            mutation["Fingerprint"] = new(fingerprint);
            mutation["Revision"] = Number(committed);
            CacheRetention.ExpireAfter(mutation, now, CacheRetention.Receipts);
            // Persist the receipt atomically with the mutation so retries can replay its committed revision.
            writes.Add(new() { Put = new() { TableName = _table, Item = mutation, ConditionExpression = Absent } });

            try
            {
                await repository.TransactWriteAsync(DynamoDbTableType.DistCache, writes, token);
                return new(CacheOperationOutcome.Ok, Revision: committed);
            }
            catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(reason =>
                reason.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
            {
                // Retry from fresh reads. Once the budget is used up, a failed condition means the observed state
                // changed: return a matching receipt or a conflict. Lost write races alone say nothing about the
                // request, so report a retryable failure instead of a false conflict.
                if (attempt == 7)
                {
                    var conditionFailed = ex.CancellationReasons.Any(reason => reason.Code == "ConditionalCheckFailed");
                    if (conditionFailed)
                    {
                        return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                    }

                    throw new InvalidOperationException("Session transaction contention exceeded its retry budget.", ex);
                }
            }
            catch (TransactionConflictException) when (attempt < 7)
            {
                // Retry the storage transaction using the original mutation identity.
            }

            await Task.Delay(10 * (attempt + 1), token);
        }
    }

    private async Task<int> CountSessionsAsync(CancellationToken token)
    {
        // The count is spread over a fixed set of shards; one strongly consistent query reads all of them.
        var query = new QueryRequest
        {
            TableName = _table,
            ConsistentRead = true,
            KeyConditionExpression = $"{KeyAttributes.PK} = :partition AND begins_with({KeyAttributes.SK}, :prefix)",
            ExpressionAttributeValues = new()
            {
                [":partition"] = new(CacheKeyFactory.SessionCountPartition),
                [":prefix"] = new(CacheKeyFactory.SessionCountShardPrefix)
            }
        };
        var shards = await db.QueryAsync(query, token);
        return shards.Items.Sum(shard => int.Parse(shard.GetValueOrDefault("Total")?.N ?? "0", CultureInfo.InvariantCulture));
    }

    private static bool ValidGracePeriod(SessionPresenceChange presence)
    {
        // Only a disconnect carries a grace period, and it can never exceed the shared maximum.
        if (presence.GracePeriod is not { } grace)
        {
            return true;
        }

        var withinLimit = grace >= TimeSpan.Zero && grace <= TurnDeadlineRules.DisconnectGrace;
        return !presence.Connected && withinLimit;
    }

    private bool CanCommit(SessionState? previous, SessionState state, LobbyItem? lobby)
    {
        // Once a session exists, its participants, seats, and match settings are immutable; ended sessions cannot commit again.
        if (previous != null && (previous.EndedAt != null ||
            (previous.StartedAt != null && previous.StartedAt != state.StartedAt) ||
            !SameSeat(previous.Player1!, previous.First, state.Player1!, state.First) ||
            !SameSeat(previous.Player2!, previous.Second, state.Player2!, state.Second) ||
            previous.Variant != state.Variant || previous.Modus != state.Modus || previous.Type != state.Type || previous.BotLevel != state.BotLevel))
        {
            return false;
        }

        if (previous?.StartedAt != null)
        {
            // An already-started session may advance while preserving the immutable match identity checked above.
            return true;
        }

        // A first start requires a live, compatible lobby and valid participant seats.
        if (state.EndedAt != null || lobby == null || lobby.ExpiresAt <= clock.GetUtcNow() ||
            lobby.Variant != state.Variant || lobby.Mode != state.Modus || lobby.Type != state.Type || lobby.BotLevel != state.BotLevel ||
            lobby.SecondPlayerId is not Guid second || state.Player1!.Id == Guid.Empty)
        {
            return false;
        }

        var firstSeat = state.Player1.Id;
        var secondSeat = state.Player2!.Id;
        // Each occupied seat must belong to a lobby participant; the bot seat is determined by the lobby's bot level.
        var validFirst = firstSeat == lobby.FirstPlayerId || firstSeat == second;
        var validSecond = secondSeat == Guid.Empty || secondSeat != firstSeat && (secondSeat == lobby.FirstPlayerId || secondSeat == second);
        var bot = lobby.BotLevel != BotLevel.Unknown ? second : Guid.Empty;
        // Keep seat bot flags consistent, and do not mark the match started until both seats are occupied.
        return validFirst && validSecond && state.First.IsBot == (firstSeat == bot && bot != Guid.Empty) &&
            state.Second.IsBot == (secondSeat == bot && bot != Guid.Empty) &&
            (state.StartedAt == null || secondSeat != Guid.Empty);
    }

    private static bool SameSeat(PlayerContract before, SeatState oldSeat, PlayerContract after, SeatState newSeat)
    {
        return before.Id == Guid.Empty || before.Id == after.Id && oldSeat.IsBot == newSeat.IsBot;
    }

    private static bool ValidState(Guid id, SessionState? state)
    {
        // Require complete, match-owned state with valid content-addressed history references and coherent round/terminal fields.
        return state?.Id == id && state.Player1 != null && state.Player2 != null && state.First != null && state.Second != null &&
            state.Games != null && state.Games.All(game => game != null && game.MatchId == id &&
                game.Events is { Length: 0 } && (game.HistoryHead == null || ValidHash(game.HistoryHead))) &&
            (state.StartedAt == null ? state.Games.Length == 0 && state.GameRound == 1 : state.Games.Length > 0 && state.Games.Length == state.GameRound) &&
            (state.EndedAt == null || state.StartedAt != null && state.Winner.HasValue && state.Loser.HasValue);
    }

    private static int CompletedGameRound(SessionState? previous, SessionState state)
    {
        var index = state.Games.Length - 1;
        // Emit a round only when its final game has just entered GameOver, not on subsequent commits.
        if (index < 0 || state.Games[index].Phase != GamePhase.GameOver)
        {
            return 0;
        }

        return previous?.Games.ElementAtOrDefault(index)?.Phase == GamePhase.GameOver ? 0 : index + 1;
    }

    private static IEnumerable<Guid> Humans(LobbyItem? lobby, SessionState? state)
    {
        if (lobby != null)
        {
            // Lobby participants are authoritative before session seats are populated; omit the bot opponent.
            yield return lobby.FirstPlayerId;
            if (lobby.BotLevel == BotLevel.Unknown && lobby.SecondPlayerId is Guid second)
            {
                yield return second;
            }

            yield break;
        }

        if (state?.First.IsBot == false && state.Player1!.Id != Guid.Empty)
        {
            yield return state.Player1.Id;
        }

        if (state?.Second.IsBot == false && state.Player2!.Id != Guid.Empty)
        {
            yield return state.Player2.Id;
        }
    }

    private async Task<SessionState?> ReadRevisionAsync(Guid id, long revision, CancellationToken token)
    {
        var item = await repository.ReadAsync<MatchSessionRevisionItem>(id, string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.RevisionSortFormat, revision), token);
        return item == null ? null : JsonSerializer.Deserialize<SessionState>(Convert.FromBase64String(item.Snapshot), JsonSerializerOptions.Web);
    }

    private async Task<DistSessionResult> ConflictOrReplayAsync(DistSessionCommand command, string fingerprint, long revision, CancellationToken token)
    {
        var receipt = await ReadMutationAsync(command, fingerprint, token);
        return receipt.Outcome == CacheOperationOutcome.Missing ? new(CacheOperationOutcome.Conflict, Revision: revision) : receipt;
    }

    private async Task<DistSessionResult> ReadMutationAsync(DistSessionCommand command, string? fingerprint, CancellationToken token)
    {
        if (command.RequestId == Guid.Empty)
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var stored = await db.GetItemAsync(new GetItemRequest
        {
            TableName = _table, Key = MutationKey(command), ConsistentRead = true
        }, token);
        if (stored.Item is not { Count: > 0 } row)
        {
            return new(CacheOperationOutcome.Missing);
        }

        // A null fingerprint asks only whether the receipt exists; otherwise require an exact idempotency match.
        return fingerprint == null || row["Fingerprint"].S == fingerprint
            ? new(CacheOperationOutcome.Ok, Revision: long.Parse(row["Revision"].N, CultureInfo.InvariantCulture))
            : new(CacheOperationOutcome.Conflict);
    }

    private async Task<DistSessionResult> ReadPublicationsAsync(Guid cursor, CancellationToken token)
    {
        // Pending results are queried consistently. The cursor is the last returned result; its id selects its shard.
        var firstShard = cursor == Guid.Empty ? 0 : CacheKeyFactory.Shard(cursor, CacheKeyFactory.WorkShards);
        var start = cursor == Guid.Empty ? null : PublicationKey(cursor);
        var (items, more) = await ShardedQuery.ReadAsync(firstShard, CacheKeyFactory.WorkShards, start, 32, (shard, from, limit) =>
        {
            var partition = CacheKeyFactory.WorkPartition(CacheKeyFactory.PublicationPartitionFormat, shard);
            var query = new QueryRequest
            {
                TableName = _table, ConsistentRead = true, Limit = limit,
                KeyConditionExpression = $"{KeyAttributes.PK} = :pending",
                ExpressionAttributeValues = new() { [":pending"] = new(partition) },
                ExclusiveStartKey = from
            };
            return db.QueryAsync(query, token);
        });
        var publications = items.Select(row =>
            JsonSerializer.Deserialize<TerminalSessionResult>(row["Publication"].S, JsonSerializerOptions.Web)!).ToArray();
        Guid? next = more ? Guid.Parse(items[^1][KeyAttributes.SK].S) : null;
        return new(CacheOperationOutcome.Ok, Publications: publications, Next: next);
    }

    private async Task<DistSessionResult> ClaimPublicationAsync(Guid id, CancellationToken token)
    {
        // One claim per attempt keeps game servers from publishing the same result concurrently. The lapse also spaces out retries.
        var now = clock.GetUtcNow();
        var until = now + PublicationClaimDuration;
        var update = new UpdateItemRequest
        {
            TableName = _table,
            Key = PublicationKey(id),
            ConditionExpression = "attribute_exists(Publication) AND (attribute_not_exists(ClaimedUntil) OR ClaimedUntil <= :now)",
            UpdateExpression = "SET ClaimedUntil = :until ADD Attempts :one",
            ExpressionAttributeValues = new()
            {
                [":now"] = new(DateTimeHelper.FormatUtc(now.UtcDateTime)),
                [":until"] = new(DateTimeHelper.FormatUtc(until.UtcDateTime)),
                [":one"] = new() { N = "1" }
            },
            ReturnValues = ReturnValue.UPDATED_NEW
        };
        try
        {
            var response = await db.UpdateItemAsync(update, token);
            var attempt = int.Parse(response.Attributes["Attempts"].N, CultureInfo.InvariantCulture);
            return new(CacheOperationOutcome.Ok, Attempt: attempt);
        }
        catch (ConditionalCheckFailedException)
        {
            return new(CacheOperationOutcome.Conflict);
        }
    }

    private async Task<DistSessionResult> AcknowledgeAsync(Guid id, CancellationToken token)
    {
        await db.DeleteItemAsync(new DeleteItemRequest { TableName = _table, Key = PublicationKey(id) }, token);
        return new(CacheOperationOutcome.Ok);
    }

    private static Dictionary<string, AttributeValue> MutationKey(DistSessionCommand command)
    {
        return Key(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.MatchPartitionFormat, command.Id), $"MUTATION#{command.RequestId:N}");
    }

    private static Dictionary<string, AttributeValue> PublicationKey(Guid id)
    {
        return Key(CacheKeyFactory.WorkPartition(CacheKeyFactory.PublicationPartitionFormat, id), id.ToString("N"));
    }

    private static Dictionary<string, AttributeValue> Key(string partition, string sort)
    {
        return new() { [KeyAttributes.PK] = new(partition), [KeyAttributes.SK] = new(sort) };
    }

    private TransactWriteItem Delete(Dictionary<string, AttributeValue> key, string? condition)
    {
        return new() { Delete = new() { TableName = _table, Key = key, ConditionExpression = condition } };
    }

    private TransactWriteItem Check(Dictionary<string, AttributeValue> key, string condition, Dictionary<string, AttributeValue>? values = null)
    {
        return new() { ConditionCheck = new() { TableName = _table, Key = key, ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private async Task<DistSessionResult> HistoryAsync(string operation, DistSessionCommand request, CancellationToken token)
    {
        // Both history reads and writes address chunks by their SHA-256 content address.
        if (!ValidHash(request.Hash))
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        if (operation == SessionCommands.ReadHistory)
        {
            var item = await ReadChunkAsync(request.Id, request.Hash!, token);
            return item == null ? new(CacheOperationOutcome.Missing) :
                new(CacheOperationOutcome.Ok, History: JsonSerializer.Deserialize<GameHistoryChunk>(Convert.FromBase64String(item.Data), JsonSerializerOptions.Web));
        }
        
        var chunk = request.History;
        // Validate the chunk's size, successor address, and claimed address before storing immutable data.
        if (chunk?.Events is not { Length: > 0 and <= GameHistoryChunk.MaxEvents } ||
            chunk.Next != null && !ValidHash(chunk.Next) || chunk.Address() != request.Hash)
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        var bytes = JsonSerializer.SerializeToUtf8Bytes(chunk, JsonSerializerOptions.Web);
        if (bytes.Length > MaxPayloadBytes)
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        if (!await AcceptsHistoryAsync(request.Id, token))
        {
            return new(CacheOperationOutcome.Conflict);
        }

        if (chunk.Next != null && await ReadChunkAsync(request.Id, chunk.Next, token) == null)
        {
            return new(CacheOperationOutcome.Missing);
        }
        
        // Identical addresses have identical bytes and successors, including on retry.
        var page = new SessionPageItem(request.Id, request.Hash!, chunk.Next, Convert.ToBase64String(bytes));
        // Pages of earlier revisions are never deleted explicitly; rewriting a page refreshes its expiry.
        var pageWrite = Put(page, null).ExpireAfter(clock.GetUtcNow(), CacheRetention.Sessions);
        await repository.TransactWriteAsync(DynamoDbTableType.DistCache, [pageWrite], token);
        return new(CacheOperationOutcome.Ok);
    }

    private async Task<bool> AcceptsHistoryAsync(Guid id, CancellationToken token)
    {
        // Pages belong to a live session, or to a lobby whose first session commit is still pending.
        // A retirement racing this check only leaves an orphaned page, which expires with the session.
        var head = await repository.ReadAsync<MatchSessionHeadItem>(id, CacheKeyFactory.SessionSortKey, token);
        if (head != null)
        {
            // A negative revision marks a retired session.
            return head.CurrentRevision > 0;
        }

        return await repository.ReadAsync<LobbyItem>(id, CacheKeyFactory.LobbySortKey, token) != null;
    }

    private Task<SessionPageItem?> ReadChunkAsync(Guid id, string hash, CancellationToken token)
    {
        return repository.ReadAsync<SessionPageItem>(id, string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.PageSortFormat, hash), token);
    }

    private void IndexChanges(List<TransactWriteItem> writes, Guid id, SessionState? previous, SessionState? state)
    {
        // Update the player-to-session index by membership delta, and adjust the aggregate only when session existence changes.
        var before = Players(previous);
        var after = Players(state);
        foreach (var player in before.Except(after))
        {
            writes.Add(new() { Delete = new() { TableName = _table, Key = CacheKeyFactory.SessionPlayerKey(player, id) } });
        }
        
        foreach (var player in after.Except(before))
        {
            writes.Add(new() { Put = new() { TableName = _table, Item = CacheKeyFactory.SessionPlayerKey(player, id) } });
        }
        
        if ((previous == null) != (state == null))
        {
            writes.Add(new() { Update = new()
            {
                TableName = _table, Key = CacheKeyFactory.SessionCountKey(id), UpdateExpression = "ADD #total :delta",
                ExpressionAttributeNames = new() { ["#total"] = "Total" },
                ExpressionAttributeValues = new() { [":delta"] = Number(state == null ? -1 : 1) }
            } });
        }
    }

    private static IEnumerable<Guid> Players(SessionState? state)
    {
        return Humans(null, state);
    }

    private static AttributeValue Number(long value)
    {
        return new() { N = value.ToString(CultureInfo.InvariantCulture) };
    }

    private TransactWriteItem Put<T>(T item, string? condition) where T : DistCacheItem
    {
        return new() { Put = new() { TableName = _table, Item = ItemFactoryCreator.Create<T>().CreateItem(item), ConditionExpression = condition } };
    }

    private static long LogicalRevision(long storedRevision)
    {
        return storedRevision < 0 ? checked(-storedRevision) : storedRevision;
    }

    private static bool ValidHash(string? hash)
    {
        return hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);
    }
}
