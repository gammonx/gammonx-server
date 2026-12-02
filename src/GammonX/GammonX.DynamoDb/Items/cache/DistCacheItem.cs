using Amazon.DynamoDBv2.DataModel;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Primary keys and stored discriminator of a distributed cache record.
/// </summary>
public abstract record DistCacheItem
{
    /// <summary>
    /// Gets a stable discriminator in persisted records.
    /// </summary>
    public abstract string ItemType { get; }

    /// <summary>
    /// Gets the partition key.
    /// </summary>
    [DynamoDBHashKey("PK")]
    public abstract string PK { get; }

    /// <summary>
    /// Gets the sort key.
    /// </summary>
    [DynamoDBRangeKey("SK")]
    public abstract string SK { get; }

    /// <summary>
    /// Gets the discovery partition while the record is indexed.
    /// </summary>
    [DynamoDBGlobalSecondaryIndexHashKey("GSI1PK")]
    public virtual string? GSI1PK => null;

    /// <summary>
    /// Gets the ordering key within the discovery partition.
    /// </summary>
    [DynamoDBGlobalSecondaryIndexRangeKey("GSI1SK")]
    public virtual string? GSI1SK => null;

    /// <summary>Builds an inclusive upper bound for time-ordered index queries.</summary>
    /// <param name="cutoff">Latest instant to include.</param>
    /// <returns>A key sorting after every identifier at the cutoff tick.</returns>
    public static string IndexUpperBound(DateTimeOffset cutoff)
    {
        return FormattableString.Invariant($"{cutoff.UtcTicks:D19}#~");
    }
}
