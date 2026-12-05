using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// A player's cross-mode reservation.
/// </summary>
/// <param name="PlayerId">Identifier of the player holding the reservation or obligation.</param>
/// <param name="TicketId">Identifier of the matchmaking ticket.</param>
/// <param name="MatchId">Assigned match, or null while pending.</param>
public sealed record PlayerParticipationItem(
    Guid PlayerId,
    Guid TicketId,
    Guid? MatchId) : DistCacheItem
{
    private static readonly IItemFactory<PlayerParticipationItem> Factory = ItemFactoryCreator.Create<PlayerParticipationItem>();

    /// <summary>
    /// Gets the identifier of the player holding the reservation or obligation.
    /// </summary>
    public Guid PlayerId { get; init; } = PlayerId;

    /// <summary>
    /// Gets the identifier of the matchmaking ticket.
    /// </summary>
    public Guid TicketId { get; init; } = TicketId;

    /// <summary>
    /// Gets the assigned match, or null while pending.
    /// </summary>
    public Guid? MatchId { get; init; } = MatchId;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.PlayerParticipationItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, PlayerId);

    /// <inheritdoc />
    public override string SK => Factory.SKFormat;
}
