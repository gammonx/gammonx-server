using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Provides the settings of a game analysis.
/// </summary>
public sealed class AnalysisOptions
{
    /// <summary>
    /// Gets the search depth that grades checker decisions; luck is always evaluated at one ply.
    /// </summary>
    public SearchDepth ReferenceDepth { get; init; } = SearchDepth.TwoPly;

    /// <summary>
    /// Gets the thresholds of every game modus without an entry in <see cref="ModusThresholds"/>.
    /// </summary>
    public DecisionThresholds Thresholds { get; init; } = new();

    /// <summary>
    /// Gets the thresholds per game modus that replace <see cref="Thresholds"/>.
    /// </summary>
    public IReadOnlyDictionary<GameModus, DecisionThresholds> ModusThresholds { get; init; } =
        new Dictionary<GameModus, DecisionThresholds>();

    /// <summary>
    /// Gets the version of the thresholds; it becomes part of the analysis version.
    /// </summary>
    public string ThresholdsVersion { get; init; } = "t1";

    /// <summary>
    /// Gets the number of best candidates kept per checker decision (the played move is always kept).
    /// </summary>
    public int TopCandidateCount { get; init; } = 5;

    /// <summary>
    /// Gets the number of decisions of one game that are analysed in parallel.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; } = 1;

    /// <summary>
    /// Gets the name of the net per game modus; it becomes part of the analysis version.
    /// </summary>
    public IReadOnlyDictionary<GameModus, string> NetNames { get; init; } = new Dictionary<GameModus, string>();

    /// <summary>
    /// Gets the thresholds of a game modus.
    /// </summary>
    /// <param name="modus">The game modus.</param>
    /// <returns>The modus thresholds, or <see cref="Thresholds"/> if the modus has none.</returns>
    public DecisionThresholds GetThresholds(GameModus modus)
    {
        return ModusThresholds.TryGetValue(modus, out var thresholds) ? thresholds : Thresholds;
    }

    /// <summary>
    /// Creates the analysis version from the net, reference depth, thresholds and result format.
    /// </summary>
    /// <param name="modus">The game modus.</param>
    /// <returns>A version such as <c>Backgammon:training_net.dat/2ply/t1/v2</c>.</returns>
    public string CreateVersion(GameModus modus)
    {
        var netName = NetNames.TryGetValue(modus, out var name) ? name : "unknown";
        var ply = ReferenceDepth == SearchDepth.TwoPly ? "2ply" : "1ply";
        // Separate replay-capable results from cached analyses without pre-move boards.
        return $"{modus}:{netName}/{ply}/{ThresholdsVersion}/v2";
    }

    /// <summary>
    /// Creates the analysis version of every game modus with a net in <see cref="NetNames"/>.
    /// </summary>
    /// <returns>The versions of <see cref="CreateVersion(GameModus)"/>, ordered by game modus and joined with <c>;</c>.</returns>
    public string CreateVersion()
    {
        var versions = NetNames.Keys.Order().Select(CreateVersion);
        return string.Join(';', versions);
    }
}
