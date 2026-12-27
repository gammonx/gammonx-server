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
    /// <summary>Reads the short-lived summary prepared for a match-end event.</summary>
    /// <param name="matchId">The completed match.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The decision-free view, or null on a miss.</returns>
    Task<MatchAnalysisViewPayload?> GetEventSummaryAsync(Guid matchId, CancellationToken cancellationToken);

    /// <summary>Stores a decision-free summary for both players of the completed match.</summary>
    /// <param name="summary">The event view with final scores and ordered games.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes after the cache write attempt.</returns>
    Task SetEventSummaryAsync(MatchAnalysisViewPayload summary, CancellationToken cancellationToken);

    /// <summary>Attempts to reserve analysis of a game for one owner.</summary>
    /// <param name="claim">The game, version, unique attempt and lifetime.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>True if this attempt owns the game.</returns>
    Task<bool> TryClaimGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken);

    /// <summary>Releases an analysis reservation if the owner still matches.</summary>
    /// <param name="claim">The reservation to release.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes after the release attempt.</returns>
    Task ReleaseGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken);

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

/// <summary>Identifies one attempt to analyse a versioned game.</summary>
/// <param name="MatchId">The owning match.</param>
/// <param name="GameId">The completed game.</param>
/// <param name="Version">The analysis version.</param>
/// <param name="OwnerId">The unique attempt identifier.</param>
/// <param name="LeaseSeconds">The maximum duration of the reservation in seconds.</param>
public sealed record GameAnalysisClaim(Guid MatchId, Guid GameId, string Version, Guid OwnerId, int LeaseSeconds);
