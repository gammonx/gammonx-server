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
    /// Analyses every game of a match.
    /// </summary>
    /// <param name="request">The compressed match history and the match length.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The analysis of every game and the summaries of both players.</returns>
    /// <exception cref="InvalidDataException">Thrown if the service rejects the history.</exception>
    /// <exception cref="AnalysisUnavailableException">Thrown if the service is busy, unreachable, too slow or failed.</exception>
    Task<MatchAnalysisPayload> AnalyzeMatchAsync(AnalyzeMatchRequestContract request, CancellationToken cancellationToken);
}
