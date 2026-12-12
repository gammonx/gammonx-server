using GammonX.Engine.Analysis;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Represents the grade and the luck of one checker play.
/// </summary>
/// <remarks>
/// Forced rolls are not counted as decisions, but their luck is.
/// </remarks>
public sealed class CheckerDecisionAnalysis : DecisionAnalysis
{
    /// <summary>
    /// Gets the replayed checker play.
    /// </summary>
    public required CheckerDecisionRecord Decision { get; init; }

    // <inheritdoc />
    public override DecisionRecord Record => Decision;

    /// <summary>
    /// Gets the luck of the roll for the rolling player, in match winning chances (cash games: money equity / 2).
    /// </summary>
    public required double Luck { get; init; }

    /// <summary>
    /// Gets the best candidates in ranking order, plus the played candidate if it is not among them; empty for
    /// forced rolls.
    /// </summary>
    public required IReadOnlyList<CandidateAnalysis> Candidates { get; init; }
}
