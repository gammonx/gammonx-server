using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History;
using GammonX.Server.Models;

namespace GammonX.Server.Analysis;

/// <summary>
/// Carries only the result and participant metadata needed once the session is retired.
/// </summary>
internal sealed class MatchEndSnapshot
{
    private readonly MatchHistoryResponseContract _context;
    private readonly RoundResult[] _rounds;
    private readonly int _whitePoints;
    private readonly int _blackPoints;

    internal Guid WhiteId { get; }
    internal Guid BlackId { get; }
    internal Guid LastGameId => _rounds[^1].Id;

    internal MatchEndSnapshot(IMatchSessionModel match)
    {
        WhiteId = match.Player1.Id;
        BlackId = match.Player2.Id;
        _whitePoints = match.Player1.Points;
        _blackPoints = match.Player2.Points;
        _context = new MatchHistoryResponseContract
        {
            MatchId = match.Id,
            Type = match.Type,
            Variant = match.Variant,
            Modus = match.Modus,
        };
        _rounds = match.GetGameSessions().OfType<IGameSessionModel>()
            .Where(game => game.Result.IsConcluded)
            .Select(game => new RoundResult(game.Id, game.Modus, game.Result.WinnerId, game.Result.Points))
            .ToArray();
    }

    internal async Task<MatchAnalysisViewPayload?> BuildAsync(string version, Func<Guid, Task<GameAnalysisPayload?>> read)
    {
        var games = await Task.WhenAll(_rounds.Select(round => read(round.Id)));
        var summaries = new GameAnalysisPayload[games.Length];
        for (var index = 0; index < games.Length; index++)
        {
            var game = games[index];
            if (game == null || !_rounds[index].Matches(game, WhiteId, BlackId))
            {
                return null;
            }

            summaries[index] = game;
        }

        var analysis = MatchAnalysisPayload.FromGames(_context.MatchId, summaries);
        analysis.White.Points = _whitePoints;
        analysis.Black.Points = _blackPoints;
        return MatchAnalysisViews.ToMatchView(analysis, version, _context);
    }
}

internal readonly record struct RoundResult(Guid Id, GameModus Modus, Guid? Winner, int Points)
{
    internal static bool MatchesHistory(IParsedGameHistory game, GameAnalysisPayload analysis)
    {
        var round = new RoundResult(game.Id, game.Modus, game.Winner, game.Points);
        return round.Matches(analysis, game.Player1Id, game.Player2Id);
    }

    internal bool Matches(GameAnalysisPayload game, Guid whiteId, Guid blackId)
    {
        var whitePoints = Winner == whiteId ? Points : 0;
        var blackPoints = Winner == blackId ? Points : 0;
        return game.GameId == Id && game.Modus == Modus
            && game.White.PlayerId == whiteId && game.White.Points == whitePoints
            && game.Black.PlayerId == blackId && game.Black.Points == blackPoints;
    }
}
