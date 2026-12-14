using GammonX.Server.Models;

namespace GammonX.Server.Analysis;

internal sealed record GameAnalysisJob(Guid MatchId, Guid GameId, string History, int? MatchLength, int WhitePoints, int BlackPoints)
{
    internal static GameAnalysisJob? FromSession(IMatchSessionModel match, Guid gameId)
    {
        var whiteId = match.Player1.Id;
        var blackId = match.Player2.Id;
        var whitePoints = 0;
        var blackPoints = 0;

        foreach (var game in match.GetGameSessions().OfType<IGameSessionModel>())
        {
            if (!game.Result.IsConcluded)
            {
                break;
            }

            if (game.Id == gameId)
            {
                // Sum only earlier rounds. The match totals can already include this game or later rounds.
                var history = game.GetHistory(whiteId, blackId).ToString() ?? string.Empty;
                return new GameAnalysisJob(match.Id, gameId, history, MatchAnalysisService.GetMatchLength(match.Type), whitePoints, blackPoints);
            }

            if (game.Result.WinnerId == whiteId)
            {
                whitePoints += game.Result.Points;
            }
            else if (game.Result.WinnerId == blackId)
            {
                blackPoints += game.Result.Points;
            }
        }

        return null;
    }
}
