using GammonX.Models.Enums;

namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents a doubling cube decision.
/// </summary>
/// <remarks>
/// A double decision (<see cref="CubeAction.NoDouble"/> or <see cref="CubeAction.Double"/>) is recorded for every
/// pre-roll position in which the player may double. A response (<see cref="CubeAction.Take"/> or
/// <see cref="CubeAction.Pass"/>) is recorded for every offered double.
/// </remarks>
public sealed class CubeDecisionRecord : DecisionRecord
{
    /// <summary>
    /// Gets the action the player took: <see cref="CubeAction.NoDouble"/>, <see cref="CubeAction.Double"/>,
    /// <see cref="CubeAction.Take"/> or <see cref="CubeAction.Pass"/>.
    /// </summary>
    public required CubeAction Action { get; init; }

    /// <summary>
    /// Gets a value indicating whether the decision responds to a double offered by the opponent.
    /// </summary>
    public bool IsResponse => Action is CubeAction.Take or CubeAction.Pass;
}
