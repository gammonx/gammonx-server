using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Provides the equity-loss thresholds that grade decisions of one game modus.
/// </summary>
/// <remarks>
/// Values are in EMG for 5- and 7-point matches and in cubeless money equity for cash games.
/// </remarks>
public sealed class DecisionThresholds
{
    // losses below this value are rounding noise of the evaluation, so the decision counts as best
    private const double Epsilon = 1e-9;

    /// <summary>
    /// Gets the loss below which a decision is good; at and above it starts an error.
    /// </summary>
    public double Good { get; init; } = 0.02;

    /// <summary>
    /// Gets the loss from which a decision is a blunder.
    /// </summary>
    public double Blunder { get; init; } = 0.08;

    /// <summary>
    /// Gets the minimum lead of the best move over the second-best for a brilliant move.
    /// </summary>
    public double Brilliant { get; init; } = 0.08;

    /// <summary>
    /// Gets the maximum difference between doubling and not doubling for which a correct "no double" still
    /// counts as a cube decision.
    /// </summary>
    public double CloseCube { get; init; } = 0.08;

    /// <summary>
    /// Grades a decision by its equity loss.
    /// </summary>
    /// <param name="loss">The equity lost against the best alternative.</param>
    /// <returns><see cref="DecisionClass.Best"/>, <see cref="DecisionClass.Good"/>,
    /// <see cref="DecisionClass.Error"/> or <see cref="DecisionClass.Blunder"/>.</returns>
    public DecisionClass Classify(double loss)
    {
        if (loss <= Epsilon)
        {
            return DecisionClass.Best;
        }

        if (loss < Good)
        {
            return DecisionClass.Good;
        }

        return loss < Blunder ? DecisionClass.Error : DecisionClass.Blunder;
    }
}
