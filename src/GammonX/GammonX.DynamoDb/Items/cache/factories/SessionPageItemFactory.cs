using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps content-addressed snapshot pages to cache items.
/// </summary>
public sealed class SessionPageItemFactory() : DistCacheItemFactory<SessionPageItem>(
    CacheKeyFactory.MatchPartitionFormat,
    CacheKeyFactory.PageSortFormat,
    CacheKeyFactory.PagePrefix)
{
    /// <inheritdoc />
    protected override void Write(SessionPageItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes["MatchId"] = new(item.MatchId.ToString("D"));
        attributes["Hash"] = new(item.Hash);
        attributes["Data"] = new(item.Data);
        if (item.Next != null)
        {
            attributes["Next"] = new(item.Next);
        }
    }

    /// <inheritdoc />
    public override SessionPageItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes["MatchId"].S), attributes["Hash"].S,
            attributes.GetValueOrDefault("Next")?.S, attributes["Data"].S);
    }
}
