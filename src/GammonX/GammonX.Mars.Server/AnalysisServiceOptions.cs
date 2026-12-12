using GammonX.Models.Enums;

namespace GammonX.Mars.Server;

/// <summary>
/// Provides the settings of the game analysis endpoint (configuration section <c>ANALYSIS</c>).
/// </summary>
public sealed class AnalysisServiceOptions
{
    /// <summary>
    /// Gets or sets the number of games analysed at the same time; further requests wait for a free slot.
    /// </summary>
    /// <remarks>
    /// Analyses share the CPU with the bot endpoints, which are never limited, so live bot moves keep priority.
    /// </remarks>
    public int MAX_CONCURRENT_GAMES { get; set; } = 1;

    /// <summary>
    /// Gets or sets the number of decisions of one game that are analysed in parallel.
    /// </summary>
    public int MAX_DEGREE_OF_PARALLELISM { get; set; } = 2;

    /// <summary>
    /// Gets or sets the search depth that grades checker decisions (<c>TwoPly</c> or <c>OnePly</c>).
    /// </summary>
    public SearchDepth SEARCH_DEPTH { get; set; } = SearchDepth.OnePly;

    /// <summary>
    /// Gets or sets how long a request waits for a free analysis slot before it is answered with 503.
    /// </summary>
    public int QUEUE_TIMEOUT_SECONDS { get; set; } = 30;

    /// <summary>
    /// Gets or sets the number of best candidates returned per checker decision.
    /// </summary>
    public int TOP_CANDIDATE_COUNT { get; set; } = 5;
}
