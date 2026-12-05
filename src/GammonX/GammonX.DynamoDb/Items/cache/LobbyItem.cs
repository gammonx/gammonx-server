using System.Globalization;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// The published match waiting for play to start.
/// </summary>
/// <param name="MatchId">Identifier of the associated match.</param>
/// <param name="FirstPlayerId">Identifier of the first participant.</param>
/// <param name="SecondPlayerId">Identifier of the second participant when assigned.</param>
/// <param name="Variant">Game rules used for matchmaking.</param>
/// <param name="Mode">Matchmaking mode.</param>
/// <param name="Type">Match type requested by the player.</param>
/// <param name="BotLevel">Bot difficulty selected for this lobby.</param>
/// <param name="ExpiresAt">Instant when the registration or lobby expires.</param>
public sealed record LobbyItem(
    Guid MatchId,
    Guid FirstPlayerId,
    Guid? SecondPlayerId,
    MatchVariant Variant,
    MatchModus Mode,
    MatchType Type,
    BotLevel BotLevel,
    DateTimeOffset ExpiresAt) : DistCacheItem
{
    private static readonly IItemFactory<LobbyItem> Factory = ItemFactoryCreator.Create<LobbyItem>();

    /// <summary>
    /// Gets the identifier of the associated match.
    /// </summary>
    public Guid MatchId { get; init; } = MatchId;

    /// <summary>
    /// Gets the identifier of the first participant.
    /// </summary>
    public Guid FirstPlayerId { get; init; } = FirstPlayerId;

    /// <summary>
    /// Gets the identifier of the second participant when assigned.
    /// </summary>
    public Guid? SecondPlayerId { get; init; } = SecondPlayerId;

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
    /// Gets the bot difficulty selected for this lobby.
    /// </summary>
    public BotLevel BotLevel { get; init; } = BotLevel;

    /// <summary>
    /// Gets the instant when the registration or lobby expires.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; init; } = ExpiresAt;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.MatchLobbyItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, MatchId);

    /// <inheritdoc />
    public override string SK => Factory.SKFormat;

    /// <inheritdoc />
    public override string GSI1PK => CacheKeyFactory.WorkPartition(Factory.GSI1PKFormat, MatchId);

    /// <inheritdoc />
    public override string GSI1SK => string.Format(CultureInfo.InvariantCulture, Factory.GSI1SKFormat, ExpiresAt.UtcTicks, MatchId);
}
