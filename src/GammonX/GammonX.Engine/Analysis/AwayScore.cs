namespace GammonX.Engine.Analysis;

/// <summary>
/// Represents the match score of a decision as the points each side still needs to win the match.
/// </summary>
public sealed class AwayScore
{
    /// <summary>
    /// Gets the points the deciding player still needs to win the match.
    /// </summary>
    public required int Player { get; init; }

    /// <summary>
    /// Gets the points the opponent of the deciding player still needs to win the match.
    /// </summary>
    public required int Opponent { get; init; }
}
