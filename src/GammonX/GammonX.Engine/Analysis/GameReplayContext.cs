namespace GammonX.Engine.Analysis;

/// <summary>
/// Provides the match state a game is replayed in.
/// </summary>
public sealed class GameReplayContext
{
    /// <summary>
    /// Gets the points needed to win the match, or <c>null</c> for money play (cash games).
    /// </summary>
    public required int? MatchLength { get; init; }

    /// <summary>
    /// Gets the match points of the white player before the game.
    /// </summary>
    public required int WhitePoints { get; init; }

    /// <summary>
    /// Gets the match points of the black player before the game.
    /// </summary>
    public required int BlackPoints { get; init; }
}
