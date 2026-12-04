using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Resolves the current turn deadline so the host can schedule warning and expiry callbacks.
/// </summary>
internal interface ITurnDeadlineRegistration
{
    /// <summary>
    /// Gets a host timer for the player's current obligation. In distributed mode the session transaction owns its durable registration.
    /// </summary>
    /// <param name="key">The key for the turn deadline.</param>
    /// <param name="obligation">The turn obligation.</param>
    /// <param name="connectionId">The connection ID of the player.</param>
    /// <param name="warnAt">The time at which to warn the player.</param>
    /// <param name="expiresAt">The time at which the turn expires.</param>
    /// <returns>The deadline to schedule, or null when the obligation has been superseded or suppressed.</returns>
    ValueTask<TurnDeadline?> RegisterAsync(
        CancellationTokenKey key,
        TurnObligation obligation,
        string connectionId,
        DateTimeOffset warnAt,
        DateTimeOffset expiresAt);

    /// <summary>
    /// Determines whether the deadline is still active. In distributed mode the session transaction owns its durable registration.
    /// </summary>
    /// <param name="deadline">The turn deadline.</param>
    /// <param name="forWarning">Indicates whether the check is for a warning.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    ValueTask<bool> IsActiveAsync(TurnDeadline deadline, bool forWarning, CancellationToken cancellationToken);

    /// <summary>
    /// Records that a warning has been sent for the specified deadline.
    /// In distributed mode the session transaction owns its durable registration.
    /// </summary>
    /// <param name="deadline">The turn deadline.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    ValueTask RecordWarningAsync(TurnDeadline deadline, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the presence of a player in a match session. In distributed mode the session transaction owns its durable registration.
    /// </summary>
    /// <param name="matchId">The ID of the match session.</param>
    /// <param name="playerId">The ID of the player.</param>
    /// <param name="generation">The generation of the player's connection.</param>
    /// <param name="connected">Indicates whether the player is connected.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task<bool> UpdatePresenceAsync(Guid matchId, Guid playerId, Guid generation, bool connected, CancellationToken cancellationToken);
}
