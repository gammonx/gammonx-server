using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents a replayed game with all decisions of both players in chronological order.
/// </summary>
public sealed class GameReplay
{
    /// <summary>
    /// Gets the id of the game.
    /// </summary>
    public required Guid GameId { get; init; }

    /// <summary>
    /// Gets the game modus.
    /// </summary>
    public required GameModus Modus { get; init; }

    /// <summary>
    /// Gets the id of the player with the white checkers.
    /// </summary>
    public required Guid WhitePlayerId { get; init; }

    /// <summary>
    /// Gets the id of the player with the black checkers.
    /// </summary>
    public required Guid BlackPlayerId { get; init; }

    /// <summary>
    /// Gets the id of the winner, or <c>null</c> if the game has no winner (for example a Plakoto draw).
    /// </summary>
    public required Guid? WinnerId { get; init; }

    /// <summary>
    /// Gets the points awarded to the winner.
    /// </summary>
    public required int Points { get; init; }

    /// <summary>
    /// Gets the match state the game was replayed in.
    /// </summary>
    public required GameReplayContext Context { get; init; }

    /// <summary>
    /// Gets the checker and cube decisions of both players in chronological order.
    /// </summary>
    public required IReadOnlyList<DecisionRecord> Decisions { get; init; }

    /// <summary>
    /// Gets the position after the last recorded event, not inverted, without history.
    /// </summary>
    public required BoardModelContract FinalBoard { get; init; }
}
