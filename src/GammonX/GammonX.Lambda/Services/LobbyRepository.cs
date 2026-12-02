using System.Security.Cryptography;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb;
using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

using GammonX.Models.Helpers;

using Microsoft.Extensions.Options;

namespace GammonX.Lambda.Services;

internal sealed partial class LobbyRepository(
    IDynamoDbRepository repository, 
    IOptions<DynamoDbOptions> options, 
    TimeProvider clock)
{
    private const string Absent = "attribute_not_exists(PK)";

    private const string Pending = "attribute_exists(PK) AND attribute_not_exists(MatchId)";
    
    private readonly string _table = options.Value.DYNAMODB_LIVESTATE_TABLENAME;

    internal async Task<DistLobbyResult> ExecuteAsync(string operation, Guid? actor, DistLobbyCommand command, CancellationToken token)
    {
        var mutation = operation 
            is LobbyCommands.Join 
            or LobbyCommands.Resume
            or LobbyCommands.Cancel 
            or LobbyCommands.Expire 
            or LobbyCommands.Pair
            or LobbyCommands.Retire 
            or LobbyCommands.Release;

        if (mutation && command.RequestId == Guid.Empty)
        {
            return new(DistLobbyOutcome.Invalid);
        }

        // Bind a receipt to all arguments, including the service-verified player.
        var fingerprint = mutation ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, actor, command }))) : null;
        
        for (var attempt = 0; attempt < 8; attempt++)
        {
            token.ThrowIfCancellationRequested();

            if (mutation && await ReadAsync<LobbyReceipt>(command.RequestId, token) is { } receipt)
            {
                return receipt.Fingerprint == fingerprint
                    ? JsonSerializer.Deserialize<DistLobbyResult>(receipt.Result)!
                    : new(DistLobbyOutcome.Conflict);
            }

            var writes = new List<TransactWriteItem>();
            var now = clock.GetUtcNow();
            var result = operation switch
            {
                LobbyCommands.Join or LobbyCommands.Resume => await JoinAsync(actor!.Value, command, now, writes, operation == LobbyCommands.Resume, token),
                LobbyCommands.Status or LobbyCommands.Cancel => await ParticipantAsync(operation, actor!.Value, command, now, writes, token),
                LobbyCommands.Expire => await ExpireAsync(command, now, writes, token),
                LobbyCommands.Pair => await PairAsync(command, now, writes, token),
                LobbyCommands.Lobby => await LobbyAsync(command.Id, token),
                LobbyCommands.Retire => await RetireAsync(command, writes, token),
                LobbyCommands.Participation => await ParticipationAsync(command.Id, now, token),
                LobbyCommands.Release => await ReleaseAsync(command, writes, token),
                LobbyCommands.Candidates or LobbyCommands.Lobbies => await PageAsync(operation, command, token),
                _ => new DistLobbyResult(DistLobbyOutcome.Invalid)
            };

            if (result == null)
            {
                // A release changed the reservation between two strongly consistent reads.
                continue;
            }

            // A concurrent copy may have committed between the receipt and domain reads.
            if (mutation && writes.Count == 0)
            {
                if (await ReadAsync<LobbyReceipt>(command.RequestId, token) != null)
                {
                    continue;
                }
                return result;
            }

            if (mutation)
            {
                writes.Add(Put(new LobbyReceipt(command.RequestId, fingerprint!, JsonSerializer.Serialize(result)), Absent));
            }
            if (writes.Count == 0)
            {
                return result;
            }
            try
            {
                await repository.TransactWriteAsync(DynamoDbTableType.LiveState, writes, token);
                return result;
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
        if (command.Queue is not { } queue || !ValidQueue(queue) || !double.IsFinite(command.Rating) ||
            (queue.Mode == MatchModus.Bot && queue.BotLevel.GetPlayerId() == actor))
        {
            return new(DistLobbyOutcome.Invalid);
        }
        queue = queue.Mode == MatchModus.Bot ? queue : queue with { BotLevel = BotLevel.Unknown };
        var reservation = await ReadAsync<PlayerParticipationItem>(actor, token);
        var reservationCondition = Absent;
        Dictionary<string, AttributeValue>? values = null;
        if (reservation != null)
        {
            var current = await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
            if (current == null)
            {
                return null;
            }
            if (IsLive(current, now) || current.MatchId.HasValue)
            {
                if (Ticket(current).Queue != queue)
                {
                    return new(DistLobbyOutcome.Conflict);
                }
                writes.Add(Check(reservation, "TicketId = :ticket", Values(":ticket", current.TicketId)));
                writes.Add(Check(current, current.MatchId.HasValue ? "attribute_exists(MatchId)" : Pending + " AND LastSeenAt >= :cutoff",
                    current.MatchId.HasValue ? null : Cutoff(now)));
                return new(DistLobbyOutcome.Ok, Ticket(current));
            }
            if (resumeOnly)
            {
                return new(DistLobbyOutcome.Missing);
            }
            writes.Add(Delete(current, Pending + " AND LastSeenAt < :cutoff", Cutoff(now)));
            reservationCondition = "TicketId = :ticket AND attribute_not_exists(MatchId)";
            values = Values(":ticket", current.TicketId);
        }

        if (resumeOnly)
        {
            return new(DistLobbyOutcome.Missing);
        }
        Guid? matchId = queue.Mode == MatchModus.Bot ? Guid.NewGuid() : null;
        var ticket = new QueueTicketItem(command.RequestId, actor, queue.Variant, queue.Mode, queue.Type,
            now, now, command.Rating, matchId) { RequestedBotLevel = queue.BotLevel };
        writes.Add(Put(ticket, Absent));
        writes.Add(Put(new PlayerParticipationItem(actor, ticket.TicketId, matchId), reservationCondition, values));
        if (matchId.HasValue)
        {
            writes.Add(Put(new MatchLobbyItem(matchId.Value, actor, queue.BotLevel.GetPlayerId(), queue.Variant, queue.Mode,
                queue.Type, queue.BotLevel, now + LobbyRules.StartTimeout), Absent));
        }
        return new(DistLobbyOutcome.Ok, Ticket(ticket));
    }

    private async Task<DistLobbyResult> ParticipantAsync(string operation, Guid actor, DistLobbyCommand command, DateTimeOffset now,
        List<TransactWriteItem> writes, CancellationToken token)
    {
        if (command.Renew && (command.RenewAt == null || command.RenewAt > now.AddSeconds(5)))
        {
            return new(DistLobbyOutcome.Invalid);
        }
        var reservation = await ReadAsync<PlayerParticipationItem>(actor, token);
        if (reservation == null || (reservation.TicketId != command.Id && reservation.MatchId != command.Id))
        {
            return new(DistLobbyOutcome.Missing);
        }
        var ticket = await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
        if (ticket == null || ticket.PlayerId != actor || (command.Mode != MatchModus.Unknown && ticket.Mode != command.Mode))
        {
            return new(DistLobbyOutcome.Missing);
        }
        if (ticket.MatchId.HasValue)
        {
            return new(DistLobbyOutcome.Matched, Ticket(ticket));
        }
        if (!IsLive(ticket, now))
        {
            return new(DistLobbyOutcome.Expired);
        }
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
        return new(DistLobbyOutcome.Ok, Ticket(ticket));
    }

    private async Task<DistLobbyResult> ExpireAsync(DistLobbyCommand command, DateTimeOffset now, List<TransactWriteItem> writes, CancellationToken token)
    {
        var ticket = await ReadAsync<QueueTicketItem>(command.Id, token);
        if (ticket == null)
        {
            return new(DistLobbyOutcome.Missing);
        }
        if (ticket.MatchId.HasValue || IsLive(ticket, now))
        {
            return new(DistLobbyOutcome.Conflict);
        }
        Discard(ticket, Pending + " AND LastSeenAt < :cutoff", now, writes);
        return new(DistLobbyOutcome.Ok);
    }

    private void Discard(QueueTicketItem ticket, string condition, DateTimeOffset now, List<TransactWriteItem> writes)
    {
        writes.Add(Delete(ticket, condition, Cutoff(now)));
        writes.Add(Delete(new PlayerParticipationItem(ticket.PlayerId, ticket.TicketId, null),
            "TicketId = :ticket AND attribute_not_exists(MatchId)", Values(":ticket", ticket.TicketId)));
    }

    private async Task<DistLobbyResult> PairAsync(DistLobbyCommand command, DateTimeOffset now, List<TransactWriteItem> writes, CancellationToken token)
    {
        var first = await ReadAsync<QueueTicketItem>(command.Id, token);
        var second = command.OtherId is Guid other ? await ReadAsync<QueueTicketItem>(other, token) : null;
        if (first == null || (command.OtherId.HasValue && second == null))
        {
            return new(DistLobbyOutcome.Missing);
        }
        if (first.MatchId.HasValue || second?.MatchId != null)
        {
            return new(DistLobbyOutcome.Conflict);
        }
        if (!IsLive(first, now) || (second != null && !IsLive(second, now)))
        {
            return new(DistLobbyOutcome.Expired);
        }
        if (second != null)
        {
            if (first.PlayerId == second.PlayerId || Ticket(first).Queue != Ticket(second).Queue ||
                command.BotLevel != BotLevel.Unknown ||
                (first.Mode == MatchModus.Ranked && !LobbyRules.Eligible(first.Rating, first.EnqueuedAt, second.Rating, second.EnqueuedAt, now)))
            {
                return new(DistLobbyOutcome.Invalid);
            }
        }
        else if (first.Mode != MatchModus.Ranked || !Enum.IsDefined(command.BotLevel) ||
            command.BotLevel == BotLevel.Unknown || command.BotLevel.GetPlayerId() == first.PlayerId)
        {
            return new(DistLobbyOutcome.Invalid);
        }
        var matchId = command.RequestId;
        var lobby = new MatchLobbyItem(matchId, first.PlayerId, second?.PlayerId ?? command.BotLevel.GetPlayerId(), first.Variant,
            first.Mode, first.Type, command.BotLevel, now + LobbyRules.StartTimeout);
        writes.Add(Put(lobby, Absent));
        Claim(first);
        if (second != null)
        {
            Claim(second);
        }
        return new(DistLobbyOutcome.Ok, Lobby: Lobby(lobby));

        void Claim(QueueTicketItem ticket)
        {
            var condition = Cutoff(now);
            condition[":seen"] = new(DateTimeHelper.FormatUtc(ticket.LastSeenAt.UtcDateTime));
            writes.Add(Put(ticket with { MatchId = matchId }, Pending + " AND LastSeenAt >= :cutoff AND LastSeenAt = :seen", condition));
            writes.Add(Put(new PlayerParticipationItem(ticket.PlayerId, ticket.TicketId, matchId),
                "TicketId = :ticket AND attribute_not_exists(MatchId)", Values(":ticket", ticket.TicketId)));
        }
    }

    private async Task<DistLobbyResult> LobbyAsync(Guid id, CancellationToken token)
    {
        var lobby = await ReadAsync<MatchLobbyItem>(id, token);
        if (lobby == null && (await ReadAsync<QueueTicketItem>(id, token))?.MatchId is Guid matchId)
        {
            lobby = await ReadAsync<MatchLobbyItem>(matchId, token);
        }
        return lobby == null ? new(DistLobbyOutcome.Missing) : new(DistLobbyOutcome.Ok, Lobby: Lobby(lobby));
    }

    private async Task<DistLobbyResult> ParticipationAsync(Guid player, DateTimeOffset now, CancellationToken token)
    {
        var reservation = await ReadAsync<PlayerParticipationItem>(player, token);
        if (reservation?.MatchId is Guid id)
        {
            return new(await ReadAsync<MatchLobbyItem>(id, token) == null ? DistLobbyOutcome.Missing : DistLobbyOutcome.Ok);
        }
        var pending = reservation == null ? null : await ReadAsync<QueueTicketItem>(reservation.TicketId, token);
        return new(pending != null && IsLive(pending, now) ? DistLobbyOutcome.Ok : DistLobbyOutcome.Missing);
    }

    private async Task<DistLobbyResult> RetireAsync(DistLobbyCommand command, List<TransactWriteItem> writes, CancellationToken token)
    {
        var lobby = await ReadAsync<MatchLobbyItem>(command.Id, token);
        if (lobby == null)
        {
            return new(DistLobbyOutcome.Missing);
        }
        // Deadlines are immutable. Recheck a discovered lobby against the storage clock before retiring it.
        if (command.Until is { } cutoff && (lobby.ExpiresAt > cutoff || lobby.ExpiresAt > clock.GetUtcNow()))
        {
            return new(DistLobbyOutcome.Conflict);
        }
        writes.Add(Delete(lobby, "attribute_exists(PK)"));
        if (command.Release)
        {
            await ReleaseAsync(new(lobby.FirstPlayerId, OtherId: lobby.MatchId), writes, token);
            if (lobby.BotLevel == BotLevel.Unknown && lobby.SecondPlayerId is Guid player)
            {
                await ReleaseAsync(new(player, OtherId: lobby.MatchId), writes, token);
            }
        }
        return new(DistLobbyOutcome.Ok);
    }

    private async Task<DistLobbyResult> ReleaseAsync(DistLobbyCommand command, List<TransactWriteItem> writes, CancellationToken token)
    {
        var reservation = await ReadAsync<PlayerParticipationItem>(command.Id, token);
        if (reservation == null || command.OtherId != (reservation.MatchId ?? reservation.TicketId))
        {
            return new(DistLobbyOutcome.Missing);
        }
        var condition = reservation.MatchId.HasValue ? "MatchId = :fence" : "TicketId = :fence AND attribute_not_exists(MatchId)";
        var fence = Values(":fence", command.OtherId.Value);
        writes.Add(Delete(reservation, condition, fence));
        if (await ReadAsync<QueueTicketItem>(reservation.TicketId, token) is { } ticket)
        {
            writes.Add(Delete(ticket, condition, fence));
        }
        return new(DistLobbyOutcome.Ok);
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
        return new(item.TicketId, item.PlayerId, new(item.Variant, item.Mode, item.Type, item.RequestedBotLevel),
            item.EnqueuedAt, item.LastSeenAt, item.Rating, item.MatchId);
    }

    private static DistLobby Lobby(MatchLobbyItem item)
    {
        return new(item.MatchId, item.FirstPlayerId, item.SecondPlayerId.GetValueOrDefault(),
            new(item.Variant, item.Mode, item.Type, item.BotLevel), item.ExpiresAt);
    }

    private Task<T?> ReadAsync<T>(Guid id, CancellationToken token) where T : LiveStateItem
    {
        return repository.ReadAsync<T>(id, ItemFactoryCreator.Create<T>().SKFormat, token);
    }

    private TransactWriteItem Put<T>(T item, string condition, Dictionary<string, AttributeValue>? values = null) where T : LiveStateItem
    {
        return new() { Put = new() { TableName = _table, Item = ItemFactoryCreator.Create<T>().CreateItem(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private TransactWriteItem Delete(LiveStateItem item, string condition, Dictionary<string, AttributeValue>? values = null)
    {
        return new() { Delete = new() { TableName = _table, Key = Key(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private TransactWriteItem Check(LiveStateItem item, string condition, Dictionary<string, AttributeValue>? values = null)
    {
        return new() { ConditionCheck = new() { TableName = _table, Key = Key(item),
            ConditionExpression = condition, ExpressionAttributeValues = values } };
    }

    private static Dictionary<string, AttributeValue> Key(LiveStateItem item)
    {
        return new() { ["PK"] = new(item.PK), ["SK"] = new(item.SK) };
    }

    private static Dictionary<string, AttributeValue> Values(string name, Guid id)
    {
        return new() { [name] = new(id.ToString("D")) };
    }
}
