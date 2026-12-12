using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents one replayed decision of a player together with the position it was made in.
/// </summary>
public abstract class DecisionRecord
{
    /// <summary>
    /// Gets the id of the game the decision was made in.
    /// </summary>
    public required Guid GameId { get; init; }

    /// <summary>
    /// Gets the game modus of the game the decision was made in.
    /// </summary>
    public required GameModus Modus { get; init; }

    /// <summary>
    /// Gets the zero-based index of the turn (dice roll) within the game the decision belongs to.
    /// </summary>
    /// <remarks>
    /// Cube decisions belong to the turn of the roll that follows them.
    /// </remarks>
    public required int TurnIndex { get; init; }

    /// <summary>
    /// Gets the id of the deciding player.
    /// </summary>
    public required Guid PlayerId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the deciding player plays the white checkers.
    /// </summary>
    public required bool IsWhite { get; init; }

    /// <summary>
    /// Gets the position before the decision, not inverted, without history.
    /// </summary>
    public required BoardModelContract Board { get; init; }

    /// <summary>
    /// Gets the doubling cube value before the decision; <c>1</c> for game modi without a doubling cube.
    /// </summary>
    public required int CubeValue { get; init; }

    /// <summary>
    /// Gets the doubling cube owner before the decision: <c>true</c> for white, <c>false</c> for black and
    /// <c>null</c> for a centred cube or a game modus without a doubling cube.
    /// </summary>
    public required bool? CubeOwner { get; init; }

    /// <summary>
    /// Gets the match score before the decision, or <c>null</c> for money play (cash games).
    /// </summary>
    public required AwayScore? Score { get; init; }
}
