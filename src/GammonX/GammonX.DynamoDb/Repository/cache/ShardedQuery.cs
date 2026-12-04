using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

namespace GammonX.DynamoDb.Repository;

/// <summary>
/// Reads pages from work that is spread over a fixed, ordered set of index partitions, such as the
/// <see cref="CacheKeyFactory.WorkShards"/> due-work shards or the queues of one matchmaking mode.
/// </summary>
/// <remarks>
/// Shards are read in ascending order and each shard in its key order, so a page is not ordered across shards.
/// A page continues in the next shard until it is full. Callers resume after the last returned item, so a cursor
/// only needs to identify that item and its shard.
/// </remarks>
internal static class ShardedQuery
{
    /// <summary>
    /// Reads up to <paramref name="pageSize"/> items, starting in <paramref name="firstShard"/>.
    /// </summary>
    /// <param name="firstShard">The zero-based shard to start in.</param>
    /// <param name="shardCount">The number of shards; reading stops after shard <c>shardCount - 1</c>.</param>
    /// <param name="start">The exclusive start key in <paramref name="firstShard"/>, or <see langword="null"/> to start at its beginning.</param>
    /// <param name="pageSize">The maximum number of items.</param>
    /// <param name="query">Queries one shard with an exclusive start key and a limit.</param>
    /// <returns>The items, and whether later items may exist after the last one.</returns>
    internal static async Task<(List<Dictionary<string, AttributeValue>> Items, bool More)> ReadAsync(int firstShard, int shardCount,
        Dictionary<string, AttributeValue>? start, int pageSize,
        Func<int, Dictionary<string, AttributeValue>?, int, Task<QueryResponse>> query)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        var items = new List<Dictionary<string, AttributeValue>>();
        var shard = firstShard;
        while (shard < shardCount && items.Count < pageSize)
        {
            var response = await query(shard, start, pageSize - items.Count);
            items.AddRange(response.Items ?? []);
            // DynamoDB can stop early (limit or 1 MB), so stay in the shard until it reports no further key.
            if (response.LastEvaluatedKey is { Count: > 0 } last)
            {
                start = last;
            }
            else
            {
                shard++;
                start = null;
            }
        }

        var more = shard < shardCount;
        return (items, more);
    }
}
