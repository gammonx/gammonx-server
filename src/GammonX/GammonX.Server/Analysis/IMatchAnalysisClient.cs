using GammonX.Models.Contracts;

namespace GammonX.Server.Analysis;

/// <summary>
/// Analyses stored matches with a neural net service; <see cref="MarsAnalysisClient"/> is the Mars implementation.
/// </summary>
/// <remarks>
/// <see cref="MatchAnalysisService"/> keys cached analyses with <see cref="GetVersionAsync"/>, so an implementation must
/// return a different version whenever its grading changes (for example a new net, depth or thresholds).
/// </remarks>
public interface IMatchAnalysisClient
{
    /// <summary>
    /// Gets the analysis version the service currently grades with.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The version of all game modi; it keys cached analyses.</returns>
    /// <exception cref="AnalysisUnavailableException">Thrown if the service is unreachable, too slow or failed.</exception>
    Task<string> GetVersionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Analyses one game in its match context.
    /// </summary>
    /// <param name="request">The game history, match length and points before the game.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The analysis of both players.</returns>
    Task<GameAnalysisPayload> AnalyzeGameAsync(AnalyzeGameRequestContract request, CancellationToken cancellationToken);

    /// <summary>
    /// Analyses the requested games of a match.
    /// </summary>
    /// <param name="request">The compressed match history, the match length and the optional game selection.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The requested game analyses and the combined summaries for those games.</returns>
    /// <exception cref="InvalidDataException">Thrown if the service rejects the history.</exception>
    /// <exception cref="AnalysisUnavailableException">Thrown if the service is busy, unreachable, too slow or failed.</exception>
    Task<MatchAnalysisPayload> AnalyzeMatchAsync(AnalyzeMatchRequestContract request, CancellationToken cancellationToken);
}
