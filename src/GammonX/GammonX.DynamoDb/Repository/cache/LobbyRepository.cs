using System.Security.Cryptography;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

using GammonX.Models.Helpers;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository;

/// <inheritdoc />
public sealed partial class LobbyRepository(
    IDynamoDbRepository repository,
    IOptions<DynamoDbOptions> options,
    TimeProvider clock)
    : ICacheRepository
{
    private const string Absent = $"attribute_not_exists({KeyAttributes.PK})";

    private const string Pending = $"attribute_exists({KeyAttributes.PK}) AND attribute_not_exists(MatchId)";

    private readonly string _table = options.Value.DYNAMODB_CACHE_TABLENAME;

    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync<TCommand, TResult>(
        string operation,
        Guid? actor,
        TCommand command,
        CancellationToken token)
        where TResult : DistResultBase
    {
        var lobbyCommand = command as DistLobbyCommand;
        ArgumentNullException.ThrowIfNull(lobbyCommand, nameof(command));

        // Mutations are receipt-backed so callers can safely retry them; reads do not need a request id.
        var mutation = operation
            is LobbyCommands.Join
            or LobbyCommands.Resume
            or LobbyCommands.Cancel
            or LobbyCommands.Expire
            or LobbyCommands.Pair
            or LobbyCommands.Retire
            or LobbyCommands.Release;

        // A request id is the idempotency key for every state-changing operation.
        if (mutation && lobbyCommand.RequestId == Guid.Empty)
        {
            return (TResult)(new DistLobbyResult(CacheOperationOutcome.Invalid) as DistResultBase);
        }

        // Bind a receipt to all arguments, including the service-verified player.
        string? fingerprint = null;
        if (mutation)
        {
            var receiptInput = new { operation, actor, command };
            var receiptBytes = JsonSerializer.SerializeToUtf8Bytes(receiptInput);
            fingerprint = Convert.ToHexString(SHA256.HashData(receiptBytes));
        }

        for (var attempt = 0; attempt < 8; attempt++)
        {
            token.ThrowIfCancellationRequested();

            // Replay an identical mutation before reading current state; reject reuse of its id for different input.
            if (mutation && await ReadAsync<LobbyReceipt>(lobbyCommand.RequestId, token) is { } receipt)
            {
                return receipt.Fingerprint == fingerprint
                    ? JsonSerializer.Deserialize<TResult>(receipt.Result)!
                    : (TResult)(new DistLobbyResult(CacheOperationOutcome.Conflict) as DistResultBase);
            }

            var writes = new List<TransactWriteItem>();
            var now = clock.GetUtcNow();
            // Handlers read the required records and stage conditional writes; all staged writes commit together below.
            var result = operation switch
            {
                LobbyCommands.Join or LobbyCommands.Resume => await JoinAsync(actor!.Value, lobbyCommand, now, writes, operation == LobbyCommands.Resume, token),
                LobbyCommands.Status or LobbyCommands.Cancel => await ParticipantAsync(operation, actor!.Value, lobbyCommand, now, writes, token),
                LobbyCommands.Expire => await ExpireAsync(lobbyCommand, now, writes, token),
                LobbyCommands.Pair => await PairAsync(lobbyCommand, now, writes, token),
                LobbyCommands.Lobby => await LobbyAsync(lobbyCommand.Id, token),
                LobbyCommands.Retire => await RetireAsync(lobbyCommand, writes, token),
                LobbyCommands.Participation => await ParticipationAsync(lobbyCommand.Id, now, token),
                LobbyCommands.Release => await ReleaseUnmanagedAsync(lobbyCommand, writes, token),
                LobbyCommands.Candidates or LobbyCommands.Lobbies => await PageAsync(operation, lobbyCommand, token),
                _ => new DistLobbyResult(CacheOperationOutcome.Invalid)
            };

            if (result == null)
            {
                // A release changed the reservation between two strongly consistent reads.
                continue;
            }

            // A no-write result can be a read-only outcome or an idempotent mutation. Recheck for a receipt
            // because another copy may have committed after the first receipt lookup.
            if (mutation && writes.Count == 0)
            {
                if (await ReadAsync<LobbyReceipt>(lobbyCommand.RequestId, token) != null)
                {
                    continue;
                }
                return (TResult)(result as DistResultBase);
            }

            // Store the successful result in the same transaction as the state changes, making retries replay it.
            if (mutation)
            {
                var newReceipt = new LobbyReceipt(lobbyCommand.RequestId, fingerprint!, JsonSerializer.Serialize(result));
                writes.Add(Put(newReceipt, Absent).ExpireAfter(now, CacheRetention.Receipts));
            }
            if (writes.Count == 0)
            {
                return (TResult)(result as DistResultBase);
            }
            try
            {
                await repository.TransactWriteAsync(DynamoDbTableType.DistCache, writes, token);
                return (TResult)(result as DistResultBase);
            }
            catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(reason =>
                reason.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
            {
                // Re-read both the original receipt and current state before deciding the race.
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(2, 12) * (attempt + 1)), token);
            }
            catch (TransactionConflictException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (attempt + 1)), token);
            }
        }
        throw new InvalidOperationException("Matchmaking transaction contention exceeded its retry budget.");
    }

    private async Task<DistLobbyResult?> JoinAsync(Guid actor, DistLobbyCommand command, DateTimeOffset now, List<TransactWriteItem> writes, bool resumeOnly, CancellationToken token)
    {
        // Reject malformed queues, non-finite ratings, and bot requests that resolve to the requesting player.
        if (command.Queue is not { } queue || !ValidQueue(queue) || !double.IsFinite(command.Rating) ||
            (queue.Mode == MatchModus.Bot && queue.BotLevel.GetPlayerId() == actor))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        // Bot level only distinguishes bot queues; normalize it away for human queues.
        queue = queue.Mode == MatchModus.Bot ? queue : queue with { BotLevel = BotLevel.Unknown };
        var reservation = await ReadAsync<PlayerParticipationItem>(actor, token);
        var reservationCondition = Absent;
        Dictionary<string, AttributeValue>? values = null;
        if (reservation != null)
        {
            var current = await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
            // The reservation changed between reads; retry the operation against a consistent snapshot.
            if (current == null)
            {
                return null;
            }

            // Preserve a live ticket or an already matched ticket. Resuming is only valid for the same queue.
            if (IsLive(current, now) || current.MatchId.HasValue)
            {
                if (Ticket(current).Queue != queue)
                {
                    return new(CacheOperationOutcome.Conflict);
                }
                writes.Add(Check(reservation, "TicketId = :ticket", Values(":ticket", current.TicketId)));
                writes.Add(Check(current, current.MatchId.HasValue ? "attribute_exists(MatchId)" : Pending + " AND LastSeenAt >= :cutoff",
                    current.MatchId.HasValue ? null : Cutoff(now)));
                return new(CacheOperationOutcome.Ok, Ticket(current));
            }

            // This reservation is stale. Delete its ticket and fence the replacement reservation on the old ticket id.
            if (resumeOnly)
            {
                return new(CacheOperationOutcome.Missing);
            }
            writes.Add(Delete(current, Pending + " AND LastSeenAt < :cutoff", Cutoff(now)));
            reservationCondition = "TicketId = :ticket AND attribute_not_exists(MatchId)";
            values = Values(":ticket", current.TicketId);
        }

        // Resume never creates a new ticket; only Join may replace a stale reservation or enqueue anew.
        if (resumeOnly)
        {
            return new(CacheOperationOutcome.Missing);
        }
        Guid? matchId = queue.Mode == MatchModus.Bot ? Guid.NewGuid() : null;
        var ticket = new QueueTicketItem(command.RequestId, actor, queue.Variant, queue.Mode, queue.Type,
            now, now, command.Rating, matchId) { RequestedBotLevel = queue.BotLevel };
        writes.Add(Put(ticket, Absent));
        var participation = new PlayerParticipationItem(actor, ticket.TicketId, matchId);
        writes.Add(Put(participation, reservationCondition, values));
        // Bot tickets are paired immediately, so create their lobby in the same transaction.
        if (matchId.HasValue)
        {
            var botLobby = new LobbyItem(matchId.Value, actor, queue.BotLevel.GetPlayerId(), queue.Variant, queue.Mode,
                queue.Type, queue.BotLevel, now + LobbyRules.StartTimeout);
            writes.Add(Put(botLobby, Absent));
        }
        return new(CacheOperationOutcome.Ok, Ticket(ticket));
    }

    private async Task<DistLobbyResult> ParticipantAsync(string operation, Guid actor, DistLobbyCommand command, DateTimeOffset now,
        List<TransactWriteItem> writes, CancellationToken token)
    {
        // Do not accept missing renewal times or client timestamps too far in the future.
        if (command.Renew && (command.RenewAt == null || command.RenewAt > now.AddSeconds(5)))
        {
            return new(CacheOperationOutcome.Invalid);
        }
        var reservation = await ReadAsync<PlayerParticipationItem>(actor, token);
        // The caller must own a reservation, and the supplied id must identify its ticket or matched lobby.
        if (reservation == null || (reservation.TicketId != command.Id && reservation.MatchId != command.Id))
        {
            return new(CacheOperationOutcome.Missing);
        }
        var ticket = await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
        // Revalidate ownership and any requested mode against the ticket before exposing or changing it.
        if (ticket == null || ticket.PlayerId != actor || (command.Mode != MatchModus.Unknown && ticket.Mode != command.Mode))
        {
            return new(CacheOperationOutcome.Missing);
        }

        // Once paired, the ticket remains a matched result even if its queue inactivity window has elapsed.
        if (ticket.MatchId.HasValue)
        {
            return new(CacheOperationOutcome.Matched, Ticket(ticket));
        }
        if (!IsLive(ticket, now))
        {
            return new(CacheOperationOutcome.Expired);
        }

        // Cancel removes both records; renewal only extends activity when the client supplies a newer poll time.
        if (operation == LobbyCommands.Cancel)
        {
            Discard(ticket, Pending + " AND LastSeenAt >= :cutoff", now, writes);
        }
        else if (command.Renew && command.RenewAt is { } renewal && (ticket.LastPollAt == null || renewal > ticket.LastPollAt))
        {
            var condition = Cutoff(now);
            condition[":seen"] = new(DateTimeHelper.FormatUtc(ticket.LastSeenAt.UtcDateTime));
            condition[":poll"] = new(DateTimeHelper.FormatUtc(renewal.UtcDateTime));
            ticket = ticket with { LastSeenAt = now, LastPollAt = renewal.ToUniversalTime() };
            writes.Add(Put(ticket, Pending + " AND LastSeenAt = :seen AND LastSeenAt >= :cutoff AND (attribute_not_exists(LastPollAt) OR LastPollAt < :poll)", condition));
        }
        return new(CacheOperationOutcome.Ok, Ticket(ticket));
    }

    private async Task<DistLobbyResult> ExpireAsync(DistLobbyCommand command, DateTimeOffset now, List<TransactWriteItem> writes, CancellationToken token)
    {
        var ticket = await ReadAsync<QueueTicketItem>(command.Id, token);
        if (ticket == null)
        {
            return new(CacheOperationOutcome.Missing);
        }

        // Only stale, unpaired tickets may expire; paired tickets belong to the lobby lifecycle instead.
        if (ticket.MatchId.HasValue || IsLive(ticket, now))
        {
            return new(CacheOperationOutcome.Conflict);
        }
        Discard(ticket, Pending + " AND LastSeenAt < :cutoff", now, writes);
        return new(CacheOperationOutcome.Ok);
    }

    private void Discard(QueueTicketItem ticket, string condition, DateTimeOffset now, List<TransactWriteItem> writes)
    {
        // Remove the ticket and its matching pending reservation atomically, guarded against concurrent pairing or renewal.
        writes.Add(Delete(ticket, condition, Cutoff(now)));
        var reservation = new PlayerParticipationItem(ticket.PlayerId, ticket.TicketId, null);
        writes.Add(Delete(reservation, "TicketId = :ticket AND attribute_not_exists(MatchId)", Values(":ticket", ticket.TicketId)));
    }

    private async Task<DistLobbyResult> PairAsync(DistLobbyCommand command, DateTimeOffset now, List<TransactWriteItem> writes, CancellationToken token)
    {
        var first = await ReadAsync<QueueTicketItem>(command.Id, token);
        var second = command.OtherId is Guid other ? await ReadAsync<QueueTicketItem>(other, token) : null;
        if (first == null || (command.OtherId.HasValue && second == null))
        {
            return new(CacheOperationOutcome.Missing);
        }

        // Pairing is allowed only for unpaired, active tickets.
        if (first.MatchId.HasValue || second?.MatchId != null)
        {
            return new(CacheOperationOutcome.Conflict);
        }
        if (!IsLive(first, now) || (second != null && !IsLive(second, now)))
        {
            return new(CacheOperationOutcome.Expired);
        }
        if (second != null)
        {
            // Human-vs-human pairing requires distinct players in the same queue; ranked pairs must also pass eligibility.
            if (first.PlayerId == second.PlayerId || Ticket(first).Queue != Ticket(second).Queue ||
                command.BotLevel != BotLevel.Unknown ||
                (first.Mode == MatchModus.Ranked && !LobbyRules.Eligible(first.Rating, first.EnqueuedAt, second.Rating, second.EnqueuedAt, now)))
            {
                return new(CacheOperationOutcome.Invalid);
            }
        }
        // A single ranked ticket can only be paired with a valid bot identity, never with its own player.
        else if (first.Mode != MatchModus.Ranked || !Enum.IsDefined(command.BotLevel) ||
            command.BotLevel == BotLevel.Unknown || command.BotLevel.GetPlayerId() == first.PlayerId)
        {
            return new(CacheOperationOutcome.Invalid);
        }
        var matchId = command.RequestId;
        var lobby = new LobbyItem(matchId, first.PlayerId, second?.PlayerId ?? command.BotLevel.GetPlayerId(), first.Variant,
            first.Mode, first.Type, command.BotLevel, now + LobbyRules.StartTimeout);
        writes.Add(Put(lobby, Absent));
        Claim(first);
        if (second != null)
        {
            Claim(second);
        }
        return new(CacheOperationOutcome.Ok, Lobby: Lobby(lobby));

        void Claim(QueueTicketItem ticket)
        {
            // Fence the claim on the observed activity time so concurrent renewal or pairing cancels the transaction.
            var condition = Cutoff(now);
            condition[":seen"] = new(DateTimeHelper.FormatUtc(ticket.LastSeenAt.UtcDateTime));
            writes.Add(Put(ticket with { MatchId = matchId }, Pending + " AND LastSeenAt >= :cutoff AND LastSeenAt = :seen", condition));
            var reservation = new PlayerParticipationItem(ticket.PlayerId, ticket.TicketId, matchId);
            writes.Add(Put(reservation, "TicketId = :ticket AND attribute_not_exists(MatchId)", Values(":ticket", ticket.TicketId)));
        }
    }

    private async Task<DistLobbyResult> LobbyAsync(Guid id, CancellationToken token)
    {
        var lobby = await ReadAsync<LobbyItem>(id, token);
        if (lobby == null && (await ReadAsync<QueueTicketItem>(id, token))?.MatchId is Guid matchId)
        {
            lobby = await ReadAsync<LobbyItem>(matchId, token);
        }
        return lobby == null ? new(CacheOperationOutcome.Missing) : new(CacheOperationOutcome.Ok, Lobby: Lobby(lobby));
    }

    private async Task<DistLobbyResult> ParticipationAsync(Guid player, DateTimeOffset now, CancellationToken token)
    {
        var reservation = await ReadAsync<PlayerParticipationItem>(player, token);
        if (reservation?.MatchId is Guid id)
        {
            return new(await ReadAsync<LobbyItem>(id, token) == null ? CacheOperationOutcome.Missing : CacheOperationOutcome.Ok);
        }
        var pending = reservation == null ? null : await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
        return new(pending != null && IsLive(pending, now) ? CacheOperationOutcome.Ok : CacheOperationOutcome.Missing);
    }

    private async Task<DistLobbyResult> RetireAsync(DistLobbyCommand command, List<TransactWriteItem> writes, CancellationToken token)
    {
        var lobby = await ReadAsync<LobbyItem>(command.Id, token);
        if (lobby == null)
        {
            return new(CacheOperationOutcome.Missing);
        }
        // Deadlines are immutable. Recheck a discovered lobby against the storage clock before retiring it.
        // Expiry discovery may be stale; require both the query cutoff and the storage clock to have passed the deadline.
        if (command.Until is { } cutoff && (lobby.ExpiresAt > cutoff || lobby.ExpiresAt > clock.GetUtcNow()))
        {
            return new(CacheOperationOutcome.Conflict);
        }

        // A persisted session owns the match lifecycle; the conditional check also prevents one appearing before commit.
        if (!await CanChangeWithoutSessionAsync(lobby.MatchId, writes, token))
        {
            return new(CacheOperationOutcome.Conflict);
        }

        writes.Add(Delete(lobby, $"attribute_exists({KeyAttributes.PK})"));
        var presenceKey = CacheKeyFactory.TurnPresenceKey(lobby.MatchId);
        var firstDeadline = CacheKeyFactory.TurnKey(lobby.MatchId, lobby.FirstPlayerId);
        var presenceDelete = new TransactWriteItem { Delete = new() { TableName = _table, Key = presenceKey } };
        var firstDeadlineDelete = new TransactWriteItem { Delete = new() { TableName = _table, Key = firstDeadline } };
        writes.Add(presenceDelete);
        writes.Add(firstDeadlineDelete);
        // Only human-vs-human lobbies have a second player's deadline registration.
        if (lobby.BotLevel == BotLevel.Unknown && lobby.SecondPlayerId is Guid second)
        {
            var secondDeadline = CacheKeyFactory.TurnKey(lobby.MatchId, second);
            var secondDeadlineDelete = new TransactWriteItem { Delete = new() { TableName = _table, Key = secondDeadline } };
            writes.Add(secondDeadlineDelete);
        }

        if (command.Release)
        {
            // Release both participants' reservations only when explicitly requested by the retirement command.
            var firstRelease = new DistLobbyCommand(lobby.FirstPlayerId, OtherId: lobby.MatchId);
            await ReleaseAsync(firstRelease, writes, token);
            if (lobby.BotLevel == BotLevel.Unknown && lobby.SecondPlayerId is Guid player)
            {
                var secondRelease = new DistLobbyCommand(player, OtherId: lobby.MatchId);
                await ReleaseAsync(secondRelease, writes, token);
            }
        }
        return new(CacheOperationOutcome.Ok);
    }

    private async Task<DistLobbyResult> ReleaseUnmanagedAsync(DistLobbyCommand command, List<TransactWriteItem> writes, CancellationToken token)
    {
        var result = await ReleaseAsync(command, writes, token);
        // If this release targets a lobby, discard its staged deletes if a match session now owns the match.
        if (result.Outcome == CacheOperationOutcome.Ok && command.OtherId is Guid matchId &&
            !await CanChangeWithoutSessionAsync(matchId, writes, token))
        {
            writes.Clear();
            return new(CacheOperationOutcome.Conflict);
        }

        return result;
    }

    private async Task<bool> CanChangeWithoutSessionAsync(Guid matchId, List<TransactWriteItem> writes, CancellationToken token)
    {
        // Check now and add a transaction guard to close the race with a concurrently-created session.
        if (await ReadAsync<MatchSessionHeadItem>(matchId, token) != null)
        {
            return false;
        }

        var head = new MatchSessionHeadItem(matchId, 0);
        writes.Add(Check(head, Absent));
        return true;
    }

    internal async Task<DistLobbyResult> ReleaseAsync(DistLobbyCommand command, List<TransactWriteItem> writes, CancellationToken token)
    {
        var reservation = await ReadAsync<PlayerParticipationItem>(command.Id, token);
        if (reservation == null || command.OtherId != (reservation.MatchId ?? reservation.TicketId))
        {
            return new(CacheOperationOutcome.Missing);
        }

        // MatchId fences a paired reservation; TicketId plus absence of MatchId fences a pending one.
        var condition = reservation.MatchId.HasValue ? "MatchId = :fence" : "TicketId = :fence AND attribute_not_exists(MatchId)";
        var fence = Values(":fence", command.OtherId.Value);
        writes.Add(Delete(reservation, condition, fence));
        if (await ReadAsync<QueueTicketItem>(reservation.TicketId, token) is { } ticket)
        {
            writes.Add(Delete(ticket, condition, fence));
        }
        return new(CacheOperationOutcome.Ok);
    }

    private static bool ValidQueue(DistLobbyQueue queue)
    {
        return Enum.IsDefined(queue.Variant) && queue.Variant != MatchVariant.Unknown &&
            Enum.IsDefined(queue.Type) && queue.Type != MatchType.Unknown &&
            (queue.Mode is MatchModus.Normal or MatchModus.Ranked ||
             (queue.Mode == MatchModus.Bot && Enum.IsDefined(queue.BotLevel) && queue.BotLevel != BotLevel.Unknown));
    }

    private static bool IsLive(QueueTicketItem ticket, DateTimeOffset now)
    {
        return ticket.LastSeenAt >= now - LobbyRules.Inactivity;
    }

    private static Dictionary<string, AttributeValue> Cutoff(DateTimeOffset now)
    {
        return new() { [":cutoff"] = new(DateTimeHelper.FormatUtc((now - LobbyRules.Inactivity).UtcDateTime)) };
    }

    private static DistLobbyTicket Ticket(QueueTicketItem item)
    {
        var queue = new DistLobbyQueue(item.Variant, item.Mode, item.Type, item.RequestedBotLevel);
        return new(item.TicketId, item.PlayerId, queue, item.EnqueuedAt, item.LastSeenAt, item.Rating, item.MatchId);
    }

    private static DistLobby Lobby(LobbyItem item)
    {
        return new(item.MatchId, item.FirstPlayerId, item.SecondPlayerId.GetValueOrDefault(),
            new(item.Variant, item.Mode, item.Type, item.BotLevel), item.ExpiresAt);
    }

    private Task<T?> ReadAsync<T>(Guid id, CancellationToken token) where T : DistCacheItem
    {
        return repository.ReadAsync<T>(id, ItemFactoryCreator.Create<T>().SKFormat, token);
    }

    private TransactWriteItem Put<T>(T item, string condition, Dictionary<string, AttributeValue>? values = null) where T : DistCacheItem
    {
        return new() { Put = new() { TableName = _table, Item = ItemFactoryCreator.Create<T>().CreateItem(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private TransactWriteItem Delete(DistCacheItem item, string condition, Dictionary<string, AttributeValue>? values = null)
    {
        return new() { Delete = new() { TableName = _table, Key = Key(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private TransactWriteItem Check(DistCacheItem item, string condition, Dictionary<string, AttributeValue>? values = null)
    {
        return new() { ConditionCheck = new() { TableName = _table, Key = Key(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private static Dictionary<string, AttributeValue> Key(DistCacheItem item)
    {
        return new() { [KeyAttributes.PK] = new(item.PK), [KeyAttributes.SK] = new(item.SK) };
    }

    private static Dictionary<string, AttributeValue> Values(string name, Guid id)
    {
        return new() { [name] = new(id.ToString("D")) };
    }
}
