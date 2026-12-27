using System.Globalization;

using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Defines how long cache items without an explicit delete path are kept before DynamoDB TTL removes them.
/// </summary>
/// <remarks>
/// TTL deletion is best effort and can lag the expiry by up to about two days, so readers must never rely on an
/// expired item being gone. Live sessions rewrite their head and add a new revision on every commit, and turn
/// deadlines keep commits minutes apart, so items of a live session never come close to their expiry.
/// </remarks>
internal static class CacheRetention
{
    /// <summary>
    /// The epoch-seconds attribute that TTL is enabled on for the cache table.
    /// </summary>
    internal const string TimeToLiveAttribute = "Ttl";

    /// <summary>
    /// Gets how long lobby and session mutation receipts stay available for replaying a retried request.
    /// </summary>
    internal static TimeSpan Receipts { get; } = TimeSpan.FromDays(1);

    /// <summary>
    /// Gets how long session heads, revisions, and history pages are kept after they were last written.
    /// </summary>
    internal static TimeSpan Sessions { get; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Gets how long a cached match analysis is kept after it was written.
    /// </summary>
    internal static TimeSpan Analyses { get; } = TimeSpan.FromDays(1);

    /// <summary>
    /// Adds the TTL attribute to the item written by <paramref name="write"/>.
    /// </summary>
    /// <param name="write">A transaction write that puts an item.</param>
    /// <param name="now">The current UTC time.</param>
    /// <param name="retention">How long the item is kept.</param>
    /// <returns>The same write, for chaining.</returns>
    internal static TransactWriteItem ExpireAfter(this TransactWriteItem write, DateTimeOffset now, TimeSpan retention)
    {
        var item = write.Put?.Item ?? throw new ArgumentException("Only a put can carry a time to live.", nameof(write));
        ExpireAfter(item, now, retention);
        return write;
    }

    /// <summary>
    /// Adds the TTL attribute to an item.
    /// </summary>
    /// <param name="item">The item attributes.</param>
    /// <param name="now">The current UTC time.</param>
    /// <param name="retention">How long the item is kept.</param>
    internal static void ExpireAfter(Dictionary<string, AttributeValue> item, DateTimeOffset now, TimeSpan retention)
    {
        var expiresAt = (now + retention).ToUnixTimeSeconds();
        item[TimeToLiveAttribute] = new AttributeValue { N = expiresAt.ToString(CultureInfo.InvariantCulture) };
    }
}
