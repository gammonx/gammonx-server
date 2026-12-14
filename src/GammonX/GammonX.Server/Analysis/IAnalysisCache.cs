using GammonX.Models.Contracts;

namespace GammonX.Server.Analysis;

/// <summary>
/// Caches match and game analyses by match and analysis version.
/// </summary>
/// <remarks>
/// An entry holds the analysis of both players; callers apply the visibility rules when they answer a player.
/// The cache is best effort: a failed read is a miss and a failed write is dropped.
/// </remarks>
public interface IAnalysisCache
{
    /// <summary>
    /// Gets the cached analysis of a match.
    /// </summary>
    /// <param name="matchId">The analysed match.</param>
    /// <param name="version">The analysis version the entry must have been computed with.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The analysis, or <c>null</c> if none is cached.</returns>
    Task<MatchAnalysisPayload?> GetMatchAsync(Guid matchId, string version, CancellationToken cancellationToken);

    /// <summary>
    /// Caches the analysis of a match, replacing an earlier entry of the same version.
    /// </summary>
    /// <param name="matchId">The analysed match.</param>
    /// <param name="version">The analysis version the analysis was computed with.</param>
    /// <param name="analysis">The analysis of both players.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the entry is written or dropped.</returns>
    Task SetMatchAsync(Guid matchId, string version, MatchAnalysisPayload analysis, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the cached analysis of a game.
    /// </summary>
    /// <param name="matchId">The owning match.</param>
    /// <param name="gameId">The analysed game.</param>
    /// <param name="version">The version used to compute the analysis.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The analysis, or <c>null</c> on a cache miss.</returns>
    Task<GameAnalysisPayload?> GetGameAsync(Guid matchId, Guid gameId, string version, CancellationToken cancellationToken);

    /// <summary>
    /// Caches the analysis of a game for both players.
    /// </summary>
    /// <param name="matchId">The owning match.</param>
    /// <param name="gameId">The analysed game.</param>
    /// <param name="version">The version used to compute the analysis.</param>
    /// <param name="analysis">The analysis of both players.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the entry is written or dropped.</returns>
    Task SetGameAsync(Guid matchId, Guid gameId, string version, GameAnalysisPayload analysis, CancellationToken cancellationToken);
}
