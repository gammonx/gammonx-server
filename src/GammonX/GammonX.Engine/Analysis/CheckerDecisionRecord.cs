using GammonX.Engine.Models;

namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents the checker play of one dice roll.
/// </summary>
/// <remarks>
/// Every roll is recorded, including rolls without a choice, because the luck of a turn needs every roll.
/// <see cref="IsForced"/> tells whether the roll was a decision.
/// </remarks>
public sealed class CheckerDecisionRecord : DecisionRecord
{
    /// <summary>
    /// Gets the dice values as rolled; doubles hold four values.
    /// </summary>
    public required int[] Dice { get; init; }

    /// <summary>
    /// Gets the checker moves in the order they were played; empty if no move was possible.
    /// </summary>
    public required MoveSequenceModel PlayedSequence { get; init; }

    /// <summary>
    /// Gets the number of legal move sequences with a distinct resulting position.
    /// </summary>
    public required int LegalSequenceCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether the roll left no choice (at most one distinct resulting position).
    /// </summary>
    public bool IsForced => LegalSequenceCount <= 1;
}
