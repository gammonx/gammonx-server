using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// A versioned session snapshot.
/// </summary>
/// <param name="MatchId">Identifier of the associated match.</param>
/// <param name="Revision">Sequence number of this snapshot.</param>
/// <param name="SchemaVersion">Version of the snapshot serialization format.</param>
/// <param name="Snapshot">Serialized match session state.</param>
public sealed record MatchSessionRevisionItem(
    Guid MatchId,
    long Revision,
    int SchemaVersion,
    string Snapshot) : DistCacheItem
{
    private static readonly IItemFactory<MatchSessionRevisionItem> Factory = ItemFactoryCreator.Create<MatchSessionRevisionItem>();

    /// <summary>
    /// Identifier of the associated match.
    /// </summary>
    public Guid MatchId { get; init; } = MatchId;

    /// <summary>
    /// Sequence number of this snapshot.
    /// </summary>
    public long Revision { get; init; } = Revision;

    /// <summary>
    /// Version of the snapshot serialization format.
    /// </summary>
    public int SchemaVersion { get; init; } = SchemaVersion;

    /// <summary>
    /// Serialized match session state.
    /// </summary>
    public string Snapshot { get; init; } = Snapshot;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.MatchSessionRevisionItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, MatchId);

    /// <inheritdoc />
    public override string SK
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(Revision);
            return string.Format(CultureInfo.InvariantCulture, Factory.SKFormat, Revision);
        }
    }
}
