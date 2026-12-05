using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps a distributed cache item, including its keys and optional discovery index.
/// </summary>
/// <typeparam name="T">Stored record type.</typeparam>
/// <param name="pkFormat">Partition key format.</param>
/// <param name="skFormat">Sort key format.</param>
/// <param name="skPrefix">Prefix used for sort key queries.</param>
public abstract class DistCacheItemFactory<T>(
    string pkFormat,
    string skFormat,
    string skPrefix)
    : IItemFactory<T> where T : DistCacheItem
{
    /// <inheritdoc />
    public DynamoDbTableType TableType => DynamoDbTableType.DistCache;

    /// <inheritdoc />
    public string PKFormat => pkFormat;

    /// <inheritdoc />
    public string SKFormat => skFormat;

    /// <inheritdoc />
    public string SKPrefix => skPrefix;

    /// <inheritdoc />
    public virtual string GSI1PKFormat => throw new NotSupportedException("This item has no secondary index.");

    /// <inheritdoc />
    public virtual string GSI1SKFormat => throw new NotSupportedException("This item has no secondary index.");

    /// <inheritdoc />
    public virtual string GSI1SKPrefix => throw new NotSupportedException("This item has no secondary index.");

    /// <inheritdoc />
    public Dictionary<string, AttributeValue> CreateItem(T item)
    {
        var attributes = new Dictionary<string, AttributeValue>
        {
            [KeyAttributes.PK] = new(item.PK),
            [KeyAttributes.SK] = new(item.SK),
            ["ItemType"] = new(item.ItemType)
        };

        if (item.GSI1PK is { } partition && item.GSI1SK is { } sortKey)
        {
            attributes[KeyAttributes.GSI1PK] = new(partition);
            attributes[KeyAttributes.GSI1SK] = new(sortKey);
        }

        Write(item, attributes);

        return attributes;
    }

    /// <summary>
    /// Writes the type-specific attributes.
    /// </summary>
    /// <param name="item">Source record.</param>
    /// <param name="attributes">Destination attributes.</param>
    protected abstract void Write(T item, Dictionary<string, AttributeValue> attributes);

    /// <inheritdoc />
    public abstract T CreateItem(Dictionary<string, AttributeValue> attributes);
}
