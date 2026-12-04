using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Repository;

public sealed partial class LobbyRepository
{
    // The cursor is tied to the exact query and stores the last index position to resume after.
    private sealed record PageCursor(string Partition, string? UpperBound, Guid Id, long Ticks);

    private async Task<DistLobbyResult> PageAsync(string operation, DistLobbyCommand command, CancellationToken token)
    {
        var candidates = operation == LobbyCommands.Candidates;
        // One candidate request covers every queue of a human matchmaking mode, so an idle pass costs one call.
        if (candidates && (command.Queue != null || command.Mode is not (MatchModus.Normal or MatchModus.Ranked)))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        // Each queue partition keeps its own FIFO order; the lobby expiry index is sharded by match.
        var partitions = candidates ? QueuePartitions(command.Mode) : null;
        // An upper-bound sort key includes every id at the requested UTC tick.
        var upper = command.Until.HasValue ? DistCacheItem.IndexUpperBound(command.Until.Value) : null;
        var firstShard = 0;
        Dictionary<string, AttributeValue>? start = null;
        if (command.Cursor != null)
        {
            try
            {
                // Reject cursors reused with a different mode or cutoff so pagination stays on the same query.
                var cursor = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(command.Cursor));
                var samePartitions = cursor != null && (candidates
                    ? partitions!.Contains(cursor.Partition)
                    : cursor.Partition == CacheKeyFactory.LobbyExpiryPartitionFormat);
                if (!samePartitions || cursor!.UpperBound != upper)
                {
                    return new(CacheOperationOutcome.Invalid);
                }

                // Rebuild the exclusive start key from the last evaluated index position and the item key.
                // A candidate cursor names its queue partition; a lobby cursor's match selects its expiry shard.
                var partitionFormat = candidates ? CacheKeyFactory.TicketPartitionFormat : CacheKeyFactory.MatchPartitionFormat;
                firstShard = candidates
                    ? Array.IndexOf(partitions!, cursor.Partition)
                    : CacheKeyFactory.Shard(cursor.Id, CacheKeyFactory.WorkShards);
                start = new()
                {
                    [KeyAttributes.PK] = new(string.Format(CultureInfo.InvariantCulture, partitionFormat, cursor.Id)),
                    [KeyAttributes.SK] = new(candidates ? CacheKeyFactory.TicketSortKey : CacheKeyFactory.LobbySortKey),
                    [KeyAttributes.GSI1PK] = new(candidates ? cursor.Partition : CacheKeyFactory.WorkPartition(cursor.Partition, firstShard)),
                    [KeyAttributes.GSI1SK] = new(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.TimeIndexSortFormat, cursor.Ticks, cursor.Id))
                };
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return new(CacheOperationOutcome.Invalid);
            }
        }

        const int pageSize = 32;
        var (items, more) = candidates
            ? await ShardedQuery.ReadAsync(firstShard, partitions!.Length, start, pageSize, (queue, from, limit) =>
                repository.QueryIndexPageAsync<QueueTicketItem>(partitions[queue], limit, upper, from, token))
            : await ShardedQuery.ReadAsync(firstShard, CacheKeyFactory.WorkShards, start, pageSize, (shard, from, limit) =>
                repository.QueryIndexPageAsync<LobbyItem>(CacheKeyFactory.WorkPartition(CacheKeyFactory.LobbyExpiryPartitionFormat, shard), limit, upper, from, token));

        string? next = null;
        // Another page may exist after the last returned position; encode its partition and time/id for the next request.
        if (more)
        {
            var last = items[^1];
            var parts = last[KeyAttributes.GSI1SK].S.Split('#');
            var partition = candidates ? last[KeyAttributes.GSI1PK].S : CacheKeyFactory.LobbyExpiryPartitionFormat;
            var cursor = new PageCursor(partition, upper, Guid.ParseExact(parts[1], "N"),
                long.Parse(parts[0], CultureInfo.InvariantCulture));
            next = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor));
        }

        return candidates
            ? new(CacheOperationOutcome.Ok, Tickets: items.Select(new QueueTicketItemFactory().CreateItem).Select(Ticket).ToArray(), Cursor: next)
            : new(CacheOperationOutcome.Ok, Lobbies: items.Select(new LobbyItemFactory().CreateItem).Select(Lobby).ToArray(), Cursor: next);
    }

    private static string[] QueuePartitions(MatchModus mode)
    {
        // A fixed order lets a cursor resume in the queue that held its last ticket.
        var variants = Enum.GetValues<MatchVariant>().Where(variant => variant != MatchVariant.Unknown);
        var types = Enum.GetValues<MatchType>().Where(type => type != MatchType.Unknown).ToArray();
        return variants.SelectMany(variant => types.Select(type => QueueTicketItem.QueuePartition(variant, mode, type))).ToArray();
    }
}
