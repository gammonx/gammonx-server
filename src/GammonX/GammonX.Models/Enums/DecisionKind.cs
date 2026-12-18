namespace GammonX.Models.Enums;

/// <summary>
/// Distinguishes the analysed decisions of a game.
/// </summary>
public enum DecisionKind
{
    /// <summary>
    /// The checker play of a dice roll.
    /// </summary>
    Checker = 0,

    /// <summary>
    /// A doubling cube decision: double or not, take or pass.
    /// </summary>
    Cube = 1,
}
