using GammonX.Models.History;

namespace GammonX.Engine.Analysis;

/// <summary>
/// Replays recorded game and match histories into the decisions the players made.
/// </summary>
public interface IMatchReplayService
{
    /// <summary>
    /// Replays the selected games of a match. The match score before each game includes all preceding games.
    /// </summary>
    /// <param name="history">The parsed match history.</param>
    /// <param name="matchLength">The points needed to win the match, or <c>null</c> for money play (cash games).</param>
    /// <param name="cancellationToken">Cancels the replay.</param>
    /// <param name="gameIds">The games to replay, or <c>null</c> to replay the entire match.</param>
    /// <returns>The replayed match.</returns>
    /// <exception cref="InvalidDataException">The history contains an event that is illegal at its position.</exception>
    MatchReplay ReplayMatch(
        IParsedMatchHistory history,
        int? matchLength,
        CancellationToken cancellationToken,
        IReadOnlySet<Guid>? gameIds = null);

    /// <summary>
    /// Replays one game from its initial position.
    /// </summary>
    /// <param name="history">The parsed game history.</param>
    /// <param name="context">The match state the game was played in.</param>
    /// <param name="cancellationToken">Cancels the replay.</param>
    /// <returns>The replayed game.</returns>
    /// <exception cref="InvalidDataException">The history contains an event that is illegal at its position.</exception>
    GameReplay ReplayGame(IParsedGameHistory history, GameReplayContext context, CancellationToken cancellationToken);
}
