using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>Immutable fragment of a match snapshot.</summary>
/// <param name="MatchId">Match partition.</param>
/// <param name="Hash">SHA-256 address including the next page reference.</param>
/// <param name="Next">Following page address, or null.</param>
/// <param name="Data">Base64-encoded game history chunk.</param>
public sealed record SessionPageItem(Guid MatchId, string Hash, string? Next, string Data) : DistCacheItem
{
    /// <inheritdoc />
    public override string ItemType => ItemTypes.SessionPageItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.MatchPartitionFormat, MatchId);

    /// <inheritdoc />
    public override string SK => string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.PageSortFormat, Hash);
}
