using GammonX.Models.Contracts;

namespace GammonX.Server.Services;

/// <summary>
/// Provides a lease for a distributed match session.
/// </summary>
internal interface IDistributedMatchSessionLease : IMatchSessionLease
{
    /// <summary>
    /// Attempts to abandon the lobby if it has expired.
    /// If the lobby has not expired, this method will return false.
    /// </summary>
    /// <param name="expiredAtUtc">The UTC time at which the lobby expired.</param>
    /// <returns>Boolean indicating whether the lobby was abandoned.</returns>
    ValueTask<bool> TryAbandonLobbyAsync(DateTime? expiredAtUtc);

    /// <summary>
    /// Requires expiry to use the current durable registration when committing or abandoning the match.
    /// </summary>
    /// <param name="deadline">Player and generation that triggered expiry.</param>
    void RequireDeadline(SessionDeadlineFence deadline);

    /// <summary>
    /// Requires the specified connection still to be disconnected when committing or abandoning the match.
    /// </summary>
    /// <param name="disconnect">Player and connection generation whose grace period elapsed.</param>
    void RequireDisconnected(SessionDisconnectFence disconnect);
}
