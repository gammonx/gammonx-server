namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents a replayed match.
/// </summary>
public sealed class MatchReplay
{
    /// <summary>
    /// Gets the id of the match.
    /// </summary>
    public required Guid MatchId { get; init; }

    /// <summary>
    /// Gets the id of the player with the white checkers.
    /// </summary>
    public required Guid WhitePlayerId { get; init; }

    /// <summary>
    /// Gets the id of the player with the black checkers.
    /// </summary>
    public required Guid BlackPlayerId { get; init; }

    /// <summary>
    /// Gets the points needed to win the match, or <c>null</c> for money play (cash games).
    /// </summary>
    public required int? MatchLength { get; init; }

    /// <summary>
    /// Gets the replayed games in the order they were played.
    /// </summary>
    public required IReadOnlyList<GameReplay> Games { get; init; }
}
