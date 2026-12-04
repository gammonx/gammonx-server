using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Provides isolated match snapshots and protects each committed change from competing writes.
/// </summary>
public interface IMatchSessionRepository
{
    /// <summary>
    /// Gets the session count for server metrics.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Reads a detached snapshot for the specified match.
    /// </summary>
    /// <param name="matchId">The match id to find.</param>
    /// <param name="cancellationToken">Cancels reading the match.</param>
    /// <returns>The match session model, or null if not found.</returns>
    ValueTask<IMatchSessionModel?> GetAsync(Guid matchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a detached snapshot for the specified participant.
    /// </summary>
    /// <param name="playerId">The player id to find.</param>
    /// <param name="cancellationToken">Cancels reading the match.</param>
    /// <returns>The match session model, or null if not found.</returns>
    ValueTask<IMatchSessionModel?> GetPlayersMatchAsync(Guid playerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires a working snapshot with concurrency checks when it is committed or removed.
    /// </summary>
    /// <param name="matchId">The match id to acquire.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous operation, with a lease to the match session.</returns>
    Task<IMatchSessionLease> AcquireStateAsync(Guid matchId, CancellationToken cancellationToken = default);
}
