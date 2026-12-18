using GammonX.Engine.Analysis;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Represents the grade of one replayed decision.
/// </summary>
public abstract class DecisionAnalysis
{
    /// <summary>
    /// Gets the replayed decision.
    /// </summary>
    public abstract DecisionRecord Record { get; }

    /// <summary>
    /// Gets a value indicating whether the decision counts in the summaries and error rates.
    /// </summary>
    public required bool IsCounted { get; init; }

    /// <summary>
    /// Gets the grade of the decision, or <c>null</c> if it is not counted.
    /// </summary>
    public required DecisionClass? Class { get; init; }

    /// <summary>
    /// Gets the equity lost against the best alternative (EMG in matches, money equity in cash games).
    /// </summary>
    public required double Loss { get; init; }

    /// <summary>
    /// Gets the match winning chance lost against the best alternative, or <c>null</c> in cash games.
    /// </summary>
    public required double? MwcLoss { get; init; }
}
