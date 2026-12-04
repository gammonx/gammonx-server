using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.DynamoDb.Repository;

public sealed partial class LobbyRepository
{
    // The cursor is tied to the exact query and stores the last index position to resume after.
    private sealed record PageCursor(string Partition, string? UpperBound, Guid Id, long Ticks);

    private async Task<DistLobbyResult> PageAsync(string operation, DistLobbyCommand command, CancellationToken token)
    {
        var candidates = operation == LobbyCommands.Candidates;
        // Candidate pages are only defined for human matchmaking queues; lobby pages use the expiry index.
        if (candidates && (command.Queue is not { Mode: MatchModus.Normal or MatchModus.Ranked } queue || !ValidQueue(queue)))
        {
            return new(CacheOperationOutcome.Invalid);
        }
        // Queue partitions keep one FIFO order per queue; the lobby expiry index is sharded by match.
        var partition = candidates
            ? QueueTicketItem.QueuePartition(command.Queue!.Variant, command.Queue.Mode, command.Queue.Type)
            : CacheKeyFactory.LobbyExpiryPartitionFormat;
        // An upper-bound sort key includes every id at the requested UTC tick.
        var upper = command.Until.HasValue ? DistCacheItem.IndexUpperBound(command.Until.Value) : null;
        var firstShard = 0;
        Dictionary<string, AttributeValue>? start = null;
        if (command.Cursor != null)
        {
            try
            {
                // Reject cursors reused with a different queue or cutoff so pagination stays on the same query.
                var cursor = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(command.Cursor));
                if (cursor == null || cursor.Partition != partition || cursor.UpperBound != upper)
                {
                    return new(CacheOperationOutcome.Invalid);
                }

                // Rebuild the exclusive start key from the last evaluated index position and the item key.
                // A lobby cursor's match selects its expiry shard.
                var partitionFormat = candidates ? CacheKeyFactory.TicketPartitionFormat : CacheKeyFactory.MatchPartitionFormat;
                firstShard = candidates ? 0 : CacheKeyFactory.Shard(cursor.Id, CacheKeyFactory.WorkShards);
                start = new()
                {
                    [KeyAttributes.PK] = new(string.Format(CultureInfo.InvariantCulture, partitionFormat, cursor.Id)),
                    [KeyAttributes.SK] = new(candidates ? CacheKeyFactory.TicketSortKey : CacheKeyFactory.LobbySortKey),
                    [KeyAttributes.GSI1PK] = new(candidates ? partition : CacheKeyFactory.WorkPartition(partition, firstShard)),
                    [KeyAttributes.GSI1SK] = new(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.TimeIndexSortFormat, cursor.Ticks, cursor.Id))
                };
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return new(CacheOperationOutcome.Invalid);
            }
        }
        const int pageSize = 32;
        List<Dictionary<string, AttributeValue>> items;
        Dictionary<string, AttributeValue>? last;
        if (candidates)
        {
            var page = await repository.QueryIndexPageAsync<QueueTicketItem>(partition, pageSize, upper, start, token);
            items = page.Items ?? [];
            last = page.LastEvaluatedKey is { Count: > 0 } key ? key : null;
        }
        else
        {
            var (lobbies, more) = await ShardedQuery.ReadAsync(firstShard, start, pageSize, (shard, from, limit) =>
                repository.QueryIndexPageAsync<LobbyItem>(CacheKeyFactory.WorkPartition(partition, shard), limit, upper, from, token));
            items = lobbies;
            last = more ? lobbies[^1] : null;
        }

        string? next = null;
        // Another page may exist after the last evaluated position; encode its time/id for the next request.
        if (last != null)
        {
            var parts = last[KeyAttributes.GSI1SK].S.Split('#');
            var cursor = new PageCursor(partition, upper, Guid.ParseExact(parts[1], "N"),
                long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
            next = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor));
        }
        return candidates
            ? new(CacheOperationOutcome.Ok, Tickets: items.Select(new QueueTicketItemFactory().CreateItem).Select(Ticket).ToArray(), Cursor: next)
            : new(CacheOperationOutcome.Ok, Lobbies: items.Select(new LobbyItemFactory().CreateItem).Select(Lobby).ToArray(), Cursor: next);
    }
}
