using Amazon.DynamoDBv2.Model;

using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps MatchSessionRevision records to and from DynamoDB attributes.
/// </summary>
public sealed class MatchSessionRevisionItemFactory() : DistCacheItemFactory<MatchSessionRevisionItem>(
    CacheKeyFactory.MatchPartitionFormat,
    CacheKeyFactory.RevisionSortFormat,
    CacheKeyFactory.RevisionPrefix)
{
    /// <inheritdoc />
    protected override void Write(MatchSessionRevisionItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.MatchId)] = new(item.MatchId.ToString("D"));
        attributes[nameof(item.Revision)] = new() { N = item.Revision.ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.Snapshot)] = new(item.Snapshot);
    }

    /// <inheritdoc />
    public override MatchSessionRevisionItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(MatchSessionRevisionItem.MatchId)].S),
            long.Parse(attributes[nameof(MatchSessionRevisionItem.Revision)].N, CultureInfo.InvariantCulture),
            attributes[nameof(MatchSessionRevisionItem.Snapshot)].S);
    }
}
