namespace GammonX.Models.Enums;

/// <summary>
/// Grades an analysed decision by the equity it lost against the best alternative.
/// </summary>
/// <remarks>
/// The thresholds are defined in <c>docs/match-analysis.md</c>.
/// </remarks>
public enum DecisionClass
{
    /// <summary>
    /// The best move, clearly ahead of the second-best and not the first choice of a shallow evaluation.
    /// </summary>
    Brilliant = 0,

    /// <summary>
    /// The best move or action.
    /// </summary>
    Best = 1,

    /// <summary>
    /// A small equity loss.
    /// </summary>
    Good = 2,

    /// <summary>
    /// A medium equity loss.
    /// </summary>
    Error = 3,

    /// <summary>
    /// A large equity loss.
    /// </summary>
    Blunder = 4,
}
