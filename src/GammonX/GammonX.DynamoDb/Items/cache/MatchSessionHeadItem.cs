using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// The currently committed session revision.
/// </summary>
/// <param name="MatchId">Identifier of the associated match.</param>
/// <param name="CurrentRevision">Number of the currently committed snapshot.</param>
public sealed record MatchSessionHeadItem(
    Guid MatchId,
    long CurrentRevision) : DistCacheItem
{
    private static readonly IItemFactory<MatchSessionHeadItem> Factory = ItemFactoryCreator.Create<MatchSessionHeadItem>();

    /// <summary>
    /// Gets the identifier of the associated match.
    /// </summary>
    public Guid MatchId { get; init; } = MatchId;

    /// <summary>
    /// Gets the number of the currently committed snapshot.
    /// </summary>
    public long CurrentRevision { get; init; } = CurrentRevision;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.MatchSessionHeadItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, MatchId);

    /// <inheritdoc />
    public override string SK => Factory.SKFormat;
}
