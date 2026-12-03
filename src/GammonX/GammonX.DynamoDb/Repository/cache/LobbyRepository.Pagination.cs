using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.DynamoDb.Repository;

public sealed partial class LobbyRepository
{
    private sealed record PageCursor(string Partition, string? UpperBound, Guid Id, long Ticks);

    private async Task<DistLobbyResult> PageAsync(string operation, DistLobbyCommand command, CancellationToken token)
    {
        var candidates = operation == LobbyCommands.Candidates;
        if (candidates && (command.Queue is not { Mode: MatchModus.Normal or MatchModus.Ranked } queue || !ValidQueue(queue)))
        {
            return new(CacheOperationOutcome.Invalid);
        }
        var partition = candidates
            ? QueueTicketItem.QueuePartition(command.Queue!.Variant, command.Queue.Mode, command.Queue.Type)
            : CacheKeyFactory.LobbyExpiryPartition;
        var upper = command.Until.HasValue ? DistCacheItem.IndexUpperBound(command.Until.Value) : null;
        Dictionary<string, AttributeValue>? start = null;
        if (command.Cursor != null)
        {
            try
            {
                var cursor = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(command.Cursor));
                if (cursor == null || cursor.Partition != partition || cursor.UpperBound != upper)
                {
                    return new(CacheOperationOutcome.Invalid);
                }
                var partitionFormat = candidates ? CacheKeyFactory.TicketPartitionFormat : CacheKeyFactory.MatchPartitionFormat;
                start = new()
                {
                    [KeyAttributes.PK] = new(string.Format(CultureInfo.InvariantCulture, partitionFormat, cursor.Id)),
                    [KeyAttributes.SK] = new(candidates ? CacheKeyFactory.TicketSortKey : CacheKeyFactory.LobbySortKey),
                    [KeyAttributes.GSI1PK] = new(partition),
                    [KeyAttributes.GSI1SK] = new(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.TimeIndexSortFormat, cursor.Ticks, cursor.Id))
                };
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return new(CacheOperationOutcome.Invalid);
            }
        }
        const int pageSize = 32;
        var page = candidates
            ? await repository.QueryIndexPageAsync<QueueTicketItem>(partition, pageSize, upper, start, token)
            : await repository.QueryIndexPageAsync<LobbyItem>(partition, pageSize, upper, start, token);
        string? next = null;
        if (page.LastEvaluatedKey?.Count > 0)
        {
            var parts = page.LastEvaluatedKey[KeyAttributes.GSI1SK].S.Split('#');
            var cursor = new PageCursor(partition, upper, Guid.ParseExact(parts[1], "N"),
                long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
            next = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor));
        }
        return candidates
            ? new(CacheOperationOutcome.Ok, Tickets: page.Items.Select(new QueueTicketItemFactory().CreateItem).Select(Ticket).ToArray(), Cursor: next)
            : new(CacheOperationOutcome.Ok, Lobbies: page.Items.Select(new LobbyItemFactory().CreateItem).Select(Lobby).ToArray(), Cursor: next);
    }
}
