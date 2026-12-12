using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Represents the analysis of one game.
/// </summary>
public sealed class GameAnalysis
{
    /// <summary>
    /// Gets the id of the game.
    /// </summary>
    public required Guid GameId { get; init; }

    /// <summary>
    /// Gets the game modus.
    /// </summary>
    public required GameModus Modus { get; init; }

    /// <summary>
    /// Gets the analysis version (net, reference depth and thresholds).
    /// </summary>
    public required string Version { get; init; }

    /// <summary>
    /// Gets the analysed decisions in chronological order. Cube decisions of cash games are not included.
    /// </summary>
    public required IReadOnlyList<DecisionAnalysis> Decisions { get; init; }

    /// <summary>
    /// Gets the summary of the white player.
    /// </summary>
    public required PlayerAnalysisSummaryContract White { get; init; }

    /// <summary>
    /// Gets the summary of the black player.
    /// </summary>
    public required PlayerAnalysisSummaryContract Black { get; init; }
}
