using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// A versioned session snapshot.
/// </summary>
/// <param name="MatchId">Identifier of the associated match.</param>
/// <param name="Revision">Sequence number of this snapshot.</param>
/// <param name="Snapshot">Base64-encoded match session state.</param>
public sealed record MatchSessionRevisionItem(
    Guid MatchId,
    long Revision,
    string Snapshot) : DistCacheItem
{
    private static readonly IItemFactory<MatchSessionRevisionItem> Factory = ItemFactoryCreator.Create<MatchSessionRevisionItem>();

    /// <summary>
    /// Gets the identifier of the associated match.
    /// </summary>
    public Guid MatchId { get; init; } = MatchId;

    /// <summary>
    /// Gets the sequence number of this snapshot.
    /// </summary>
    public long Revision { get; init; } = Revision;

    /// <summary>
    /// Gets the base64-encoded match session state.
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
