using System.Globalization;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// A player matchmaking ticket.
/// </summary>
/// <param name="TicketId">Identifier of the matchmaking ticket.</param>
/// <param name="PlayerId">Identifier of the player holding the reservation or obligation.</param>
/// <param name="Variant">Game rules used for matchmaking.</param>
/// <param name="Mode">Matchmaking mode.</param>
/// <param name="Type">Match type requested by the player.</param>
/// <param name="EnqueuedAt">Instant when the ticket entered the queue.</param>
/// <param name="LastSeenAt">Instant of the most recent ticket renewal.</param>
/// <param name="Rating">Player rating used for pairing.</param>
/// <param name="MatchId">Assigned match, or null while pending.</param>
public sealed record QueueTicketItem(
    Guid TicketId,
    Guid PlayerId,
    MatchVariant Variant,
    MatchModus Mode,
    MatchType Type,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset LastSeenAt,
    double Rating,
    Guid? MatchId) : DistCacheItem
{
    private static readonly IItemFactory<QueueTicketItem> Factory = ItemFactoryCreator.Create<QueueTicketItem>();

    /// <summary>
    /// Gets the identifier of the matchmaking ticket.
    /// </summary>
    public Guid TicketId { get; init; } = TicketId;

    /// <summary>
    /// Gets the identifier of the player holding the reservation or obligation.
    /// </summary>
    public Guid PlayerId { get; init; } = PlayerId;

    /// <summary>
    /// Gets the game rules used for matchmaking.
    /// </summary>
    public MatchVariant Variant { get; init; } = Variant;

    /// <summary>
    /// Gets the matchmaking mode.
    /// </summary>
    public MatchModus Mode { get; init; } = Mode;

    /// <summary>
    /// Gets the match type requested by the player.
    /// </summary>
    public MatchType Type { get; init; } = Type;

    /// <summary>
    /// Gets the instant when the ticket entered the queue.
    /// </summary>
    public DateTimeOffset EnqueuedAt { get; init; } = EnqueuedAt;

    /// <summary>
    /// Gets the instant of the most recent ticket renewal.
    /// </summary>
    public DateTimeOffset LastSeenAt { get; init; } = LastSeenAt;

    /// <summary>
    /// Gets the player rating used for pairing.
    /// </summary>
    public double Rating { get; init; } = Rating;

    /// <summary>
    /// Gets the assigned match, or null while pending.
    /// </summary>
    public Guid? MatchId { get; init; } = MatchId;

    /// <summary>
    /// Gets the original difficulty used to resume a direct bot request.
    /// </summary>
    public BotLevel RequestedBotLevel { get; init; } = BotLevel.Unknown;

    /// <summary>
    /// Gets the last accepted poll identity for ordering replayed renewals.
    /// </summary>
    public DateTimeOffset? LastPollAt { get; init; }

    /// <inheritdoc />
    public override string ItemType => ItemTypes.QueueTicketItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, TicketId);

    /// <inheritdoc />
    public override string SK => Factory.SKFormat;

    /// <inheritdoc />
    public override string? GSI1PK => MatchId.HasValue ? null : QueuePartition(Variant, Mode, Type);

    /// <inheritdoc />
    public override string? GSI1SK => MatchId.HasValue ? null : string.Format(CultureInfo.InvariantCulture, Factory.GSI1SKFormat, EnqueuedAt.UtcTicks, TicketId);

    /// <summary>Builds the discovery partition shared by pending player tickets.</summary>
    /// <param name="variant">Game rules.</param>
    /// <param name="mode">Normal or ranked matchmaking.</param>
    /// <param name="type">Requested match type.</param>
    /// <returns>The queue index partition.</returns>
    public static string QueuePartition(MatchVariant variant, MatchModus mode, MatchType type)
    {
        if (mode is not (MatchModus.Normal or MatchModus.Ranked))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return string.Format(CultureInfo.InvariantCulture, Factory.GSI1PKFormat, (int)variant, (int)mode, (int)type);
    }
}
