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
}
