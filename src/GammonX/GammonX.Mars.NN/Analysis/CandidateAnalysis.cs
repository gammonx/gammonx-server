using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Represents an evaluated alternative of a checker decision.
/// </summary>
public sealed class CandidateAnalysis
{
    /// <summary>
    /// Gets the checker moves of the candidate.
    /// </summary>
    public required MoveSequenceModel Moves { get; init; }

    /// <summary>
    /// Gets the value of the candidate for the moving player: match winning chance in matches, cubeless money
    /// equity in cash games.
    /// </summary>
    public required double Value { get; init; }

    /// <summary>
    /// Gets the moving player's chance of winning this game, or null for an equity-only evaluation.
    /// </summary>
    public required double? GameWinProbability { get; init; }

    /// <summary>
    /// Gets the equity the candidate loses against the best candidate (EMG in matches, money equity in cash games).
    /// </summary>
    public required double Loss { get; init; }

    /// <summary>
    /// Gets a value indicating whether the player played this candidate.
    /// </summary>
    public required bool IsPlayed { get; init; }
}
