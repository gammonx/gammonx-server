using Amazon.DynamoDBv2.Model;

using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps MatchSessionHead records to and from DynamoDB attributes.
/// </summary>
public sealed class MatchSessionHeadItemFactory() : DistCacheItemFactory<MatchSessionHeadItem>(
    CacheKeyFactory.MatchPartitionFormat,
    CacheKeyFactory.SessionSortKey,
    CacheKeyFactory.SessionSortKey)
{
    /// <inheritdoc />
    protected override void Write(MatchSessionHeadItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.MatchId)] = new(item.MatchId.ToString("D"));
        attributes[nameof(item.CurrentRevision)] = new() { N = item.CurrentRevision.ToString(CultureInfo.InvariantCulture) };
    }

    /// <inheritdoc />
    public override MatchSessionHeadItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(MatchSessionHeadItem.MatchId)].S),
            long.Parse(attributes[nameof(MatchSessionHeadItem.CurrentRevision)].N, CultureInfo.InvariantCulture));
    }
}
