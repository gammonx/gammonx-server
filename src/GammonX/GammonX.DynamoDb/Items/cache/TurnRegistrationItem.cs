using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// A player's scheduled warning and expiry for an outstanding obligation.
/// </summary>
/// <param name="MatchId">Identifier of the associated match.</param>
/// <param name="PlayerId">Identifier of the player holding the reservation or obligation.</param>
/// <param name="Generation">Identifier distinguishing this registration from replacements.</param>
/// <param name="Action">Outstanding action tracked by this registration.</param>
/// <param name="WarnAt">Instant when the player warning becomes due.</param>
/// <param name="ExpiresAt">Instant when the registration or lobby expires.</param>
/// <param name="WarningSent">Whether the warning has been delivered.</param>
/// <param name="GameId">Game associated with the obligation, when applicable.</param>
/// <param name="TurnNumber">Turn associated with the obligation, when applicable.</param>
/// <param name="WarningClaimId">Identity of the warning delivery attempt, if claimed.</param>
/// <param name="WarningClaimUntil">UTC instant after which the warning claim can be taken over.</param>
/// <param name="ExpiryClaimId">Identity of the worker attempt processing expiry.</param>
/// <param name="ExpiryClaimUntil">UTC instant when another worker may take over expiry processing.</param>
public sealed record TurnRegistrationItem(
    Guid MatchId,
    Guid PlayerId,
    Guid Generation,
    string Action,
    DateTimeOffset WarnAt,
    DateTimeOffset ExpiresAt,
    bool WarningSent,
    Guid? GameId,
    int? TurnNumber,
    Guid? WarningClaimId = null,
    DateTimeOffset? WarningClaimUntil = null,
    Guid? ExpiryClaimId = null,
    DateTimeOffset? ExpiryClaimUntil = null) : DistCacheItem
{
    private static readonly IItemFactory<TurnRegistrationItem> Factory = ItemFactoryCreator.Create<TurnRegistrationItem>();

    /// <summary>
    /// Gets the identifier of the associated match.
    /// </summary>
    public Guid MatchId { get; init; } = MatchId;

    /// <summary>
    /// Gets the identifier of the player holding the reservation or obligation.
    /// </summary>
    public Guid PlayerId { get; init; } = PlayerId;

    /// <summary>
    /// Gets the identifier distinguishing this registration from replacements.
    /// </summary>
    public Guid Generation { get; init; } = Generation;

    /// <summary>
    /// Gets the outstanding action tracked by this registration.
    /// </summary>
    public string Action { get; init; } = Action;

    /// <summary>
    /// Gets the instant when the player warning becomes due.
    /// </summary>
    public DateTimeOffset WarnAt { get; init; } = WarnAt;

    /// <summary>
    /// Gets the instant when the registration or lobby expires.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; init; } = ExpiresAt;

    /// <summary>
    /// Gets whether the warning has been delivered.
    /// </summary>
    public bool WarningSent { get; init; } = WarningSent;

    /// <summary>
    /// Gets the game associated with the obligation, when applicable.
    /// </summary>
    public Guid? GameId { get; init; } = GameId;

    /// <summary>
    /// Gets the turn associated with the obligation, when applicable.
    /// </summary>
    public int? TurnNumber { get; init; } = TurnNumber;

    /// <summary>Gets the identity of the latest warning delivery attempt.</summary>
    public Guid? WarningClaimId { get; init; } = WarningClaimId;

    /// <summary>Gets the UTC instant when the warning becomes available to another worker.</summary>
    public DateTimeOffset? WarningClaimUntil { get; init; } = WarningClaimUntil;

    /// <summary>Gets the identity of the worker attempt processing expiry.</summary>
    public Guid? ExpiryClaimId { get; init; } = ExpiryClaimId;

    /// <summary>Gets the UTC instant when another worker may take over expiry processing.</summary>
    public DateTimeOffset? ExpiryClaimUntil { get; init; } = ExpiryClaimUntil;

    /// <inheritdoc />
    public override string ItemType => ItemTypes.TurnRegistrationItemType;

    /// <inheritdoc />
    public override string PK => string.Format(CultureInfo.InvariantCulture, Factory.PKFormat, MatchId);

    /// <inheritdoc />
    public override string SK => string.Format(CultureInfo.InvariantCulture, Factory.SKFormat, PlayerId);

    /// <inheritdoc />
    public override string GSI1PK => CacheKeyFactory.WorkPartition(Factory.GSI1PKFormat, MatchId);

    /// <inheritdoc />
    public override string GSI1SK => string.Format(CultureInfo.InvariantCulture, Factory.GSI1SKFormat,
        (ExpiryClaimUntil ?? (WarningSent ? ExpiresAt : WarningClaimUntil ?? WarnAt)).UtcTicks, MatchId, PlayerId);
}
