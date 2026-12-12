using GammonX.Engine.Analysis;

using GammonX.Mars.NN.Models;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Represents the grade of one doubling cube decision.
/// </summary>
/// <remarks>
/// The values are cube-efficiency approximations of cubeful match equities (see <see cref="CubeEvalResultModel"/>),
/// so cube losses are approximations. A correct "no double" counts only when doubling was close.
/// </remarks>
public sealed class CubeDecisionAnalysis : DecisionAnalysis
{
    /// <summary>
    /// Gets the replayed cube decision.
    /// </summary>
    public required CubeDecisionRecord Decision { get; init; }

    // <inheritdoc />
    public override DecisionRecord Record => Decision;

    /// <summary>
    /// Gets the best action: <see cref="CubeAction.NoDouble"/> or <see cref="CubeAction.Double"/> for a double
    /// decision, <see cref="CubeAction.Take"/> or <see cref="CubeAction.Pass"/> for a response.
    /// </summary>
    public required CubeAction BestAction { get; init; }

    /// <summary>
    /// Gets the cube evaluation of the position.
    /// </summary>
    public required CubeEvalResultModel Evaluation { get; init; }
}
