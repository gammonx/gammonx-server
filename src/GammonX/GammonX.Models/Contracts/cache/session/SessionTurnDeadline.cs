using GammonX.Models.Enums;

namespace GammonX.Models.Contracts;

/// <summary>
/// Identifies the action a player must take before their deadline.
/// </summary>
public enum TurnDeadlineAction
{
    /// <summary>Join the waiting lobby.</summary>
    Join,

    /// <summary>Roll to start the match.</summary>
    StartMatch,

    /// <summary>Accept the next game after a round concludes.</summary>
    AcceptNextGame,

    /// <summary>Complete the active turn.</summary>
    PlayTurn,

    /// <summary>Respond to an outstanding doubling cube offer.</summary>
    RespondToCube,

    /// <summary>Reconnect before the disconnect grace period ends.</summary>
    Reconnect
}

/// <summary>The durable warning and expiry registration for a human participant.</summary>
/// <param name="MatchId">Match that owns the registration.</param>
/// <param name="PlayerId">Participant who owes the action.</param>
/// <param name="Generation">Identity of this registration, replaced when its deadline changes.</param>
/// <param name="Action">Action still owed by the participant.</param>
/// <param name="WarnAt">UTC instant when the warning is due.</param>
/// <param name="ExpiresAt">UTC instant when the obligation expires.</param>
/// <param name="WarningSent">Whether the warning has been delivered.</param>
/// <param name="GameId">Game associated with the obligation, if any.</param>
/// <param name="TurnNumber">Turn associated with the obligation, if any.</param>
public sealed record SessionTurnDeadline(
    Guid MatchId,
    Guid PlayerId,
    Guid Generation,
    TurnDeadlineAction Action,
    DateTimeOffset WarnAt,
    DateTimeOffset ExpiresAt,
    bool WarningSent,
    Guid? GameId = null,
    int? TurnNumber = null);

/// <summary>
/// A change to the server's current connection generation for a participant.
/// </summary>
/// <param name="PlayerId">Human participant connecting or disconnecting.</param>
/// <param name="ConnectionGeneration">Opaque identity assigned to the connection, independent of its transport address.</param>
/// <param name="Connected">Whether the connection is being opened. Closing requires the current generation.</param>
/// <param name="GracePeriod">
/// Remaining disconnect grace period when closing a connection; <c>null</c> uses <see cref="TurnDeadlineRules.DisconnectGrace"/>.
/// Must be <c>null</c> when opening a connection.
/// </param>
public sealed record SessionPresenceChange(
    Guid PlayerId,
    Guid ConnectionGeneration,
    bool Connected,
    TimeSpan? GracePeriod = null);

/// <summary>
/// Identifies the registration that must still be current for a warning or expiry.
/// </summary>
/// <param name="PlayerId">Participant who owns the deadline.</param>
/// <param name="Generation">Expected registration generation.</param>
public sealed record SessionDeadlineFence(
    Guid PlayerId,
    Guid Generation);

/// <summary>Identifies one attempt to deliver a warning to the current connection.</summary>
/// <param name="Id">Identity reused when retrying the claim or acknowledging delivery.</param>
/// <param name="ConnectionGeneration">Generation of the intended live recipient.</param>
public sealed record SessionWarningClaim(Guid Id, Guid ConnectionGeneration);

/// <summary>
/// Requires a participant's connection generation to remain disconnected before applying a grace-period outcome.
/// </summary>
/// <param name="PlayerId">Participant whose absence is being resolved.</param>
/// <param name="ConnectionGeneration">Generation of the connection that was closed.</param>
public sealed record SessionDisconnectFence(
    Guid PlayerId,
    Guid ConnectionGeneration);

/// <summary>Defines the turn and join intervals shared by both cache providers.</summary>
public static class TurnDeadlineRules
{
    /// <summary>
    /// Gets the longest time a disconnected participant may stay away before their absence is resolved.
    /// </summary>
    public static TimeSpan DisconnectGrace { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Returns the time allowed for a join or in-match action.</summary>
    /// <param name="action">Action the player owes.</param>
    /// <param name="mode">Mode for an in-match action.</param>
    /// <returns>The time from registration to expiry.</returns>
    public static TimeSpan Duration(TurnDeadlineAction action, MatchModus mode)
    {
        if (action == TurnDeadlineAction.Join)
        {
            return TimeSpan.FromSeconds(60);
        }

        return mode switch
        {
            MatchModus.Bot => TimeSpan.FromSeconds(300),
            MatchModus.Ranked => TimeSpan.FromSeconds(90),
            MatchModus.Normal => TimeSpan.FromSeconds(60),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };
    }
}
