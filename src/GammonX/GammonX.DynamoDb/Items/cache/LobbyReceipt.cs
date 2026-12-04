using System.Globalization;
using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>Records the committed answer to one retriable matchmaking command.</summary>
/// <param name="Id">Request identity.</param>
/// <param name="Fingerprint">Digest binding the operation, actor and arguments.</param>
/// <param name="Result">Serialized original result.</param>
public sealed record LobbyReceipt(Guid Id, string Fingerprint, string Result) : DistCacheItem
{
    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.ReceiptPartitionFormat, Id);

    /// <inheritdoc />
    public override string SK => CacheKeyFactory.ReceiptSortKey;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.LobbyReceiptItemType;
}

internal sealed class LobbyReceiptFactory() : DistCacheItemFactory<LobbyReceipt>(
    CacheKeyFactory.ReceiptPartitionFormat,
    CacheKeyFactory.ReceiptSortKey,
    CacheKeyFactory.ReceiptSortKey)
{
    protected override void Write(LobbyReceipt item, Dictionary<string, AttributeValue> attributes)
    {
        attributes["Id"] = new(item.Id.ToString("D"));
        attributes["Fingerprint"] = new(item.Fingerprint);
        attributes["Result"] = new(item.Result);
    }

    public override LobbyReceipt CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes["Id"].S), attributes["Fingerprint"].S, attributes["Result"].S);
    }
}
