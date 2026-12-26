using GammonX.Engine.Extensions;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Server.Analysis;

/// <summary>
/// Applies the visibility rules of <c>docs/match-analysis.md</c> to a cached match analysis: a player sees their own
/// decisions and the opponent's aggregates only.
/// </summary>
public static class MatchAnalysisViews
{
    /// <summary>
    /// Creates the match view: both players' aggregates and rating changes, and every game without its decisions.
    /// </summary>
    /// <param name="analysis">The analysis of both players.</param>
    /// <param name="version">The analysis version.</param>
    /// <param name="history">The match context with the players' rating changes.</param>
    /// <returns>The match view.</returns>
    public static MatchAnalysisViewPayload ToMatchView(MatchAnalysisPayload analysis, string version, MatchHistoryResponseContract history)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(history);

        return new MatchAnalysisViewPayload
        {
            MatchId = analysis.MatchId,
            Variant = history.Variant,
            Modus = history.Modus,
            Type = history.Type,
            Version = version,
            White = analysis.White,
            Black = analysis.Black,
            WhiteRatingChange = GetRatingChange(history, analysis.White.PlayerId),
            BlackRatingChange = GetRatingChange(history, analysis.Black.PlayerId),
            Games = analysis.Games.Select(ToGameSummary).ToArray()
        };
    }

    /// <summary>
    /// Creates a game view with both players' aggregates and the caller's own decisions.
    /// Boards and moves show the caller as white. Player identities and decision colours retain the recorded seats.
    /// </summary>
    /// <param name="game">The analysis of the game for both players.</param>
    /// <param name="playerId">The player the view is created for.</param>
    /// <returns>The game view; it has no decisions if the player did not play the game.</returns>
    public static GameAnalysisPayload ToGameView(GameAnalysisPayload game, Guid playerId)
    {
        ArgumentNullException.ThrowIfNull(game);

        var isWhite = game.White.PlayerId == playerId;
        var isBlack = game.Black.PlayerId == playerId;
        var decisions = game.Decisions
            .Where(decision => decision.IsWhite ? isWhite : isBlack)
            .Select(decision => ToPlayerView(decision, game.Modus))
            .ToArray();
        return CopyGame(game, decisions);
    }

    internal static GameAnalysisPayload ToGameSummary(GameAnalysisPayload game)
    {
        return CopyGame(game, []);
    }

    private static DecisionAnalysisContract ToPlayerView(DecisionAnalysisContract decision, GameModus modus)
    {
        if (decision.IsWhite || decision.Kind != DecisionKind.Checker)
        {
            return decision;
        }

        // The cache is shared by both seats. Project only the response into live board coordinates.
        BoardModelContract? boardBefore = null;
        if (decision.BoardBefore != null)
        {
            var board = BoardServiceFactory.Create(modus).CreateBoard(decision.BoardBefore);
            boardBefore = board.ToContract(inverted: true);
        }

        return new DecisionAnalysisContract
        {
            Kind = decision.Kind,
            TurnIndex = decision.TurnIndex,
            IsWhite = decision.IsWhite,
            Counted = decision.Counted,
            Class = decision.Class,
            Loss = decision.Loss,
            MwcLoss = decision.MwcLoss,
            Dice = decision.Dice,
            Luck = decision.Luck,
            BoardBefore = boardBefore,
            Candidates = decision.Candidates?.Select(candidate => InvertCandidate(candidate, modus)).ToArray()
        };
    }

    private static CandidateAnalysisContract InvertCandidate(CandidateAnalysisContract candidate, GameModus modus)
    {
        var moves = candidate.Moves.Select(move =>
        {
            var (from, to) = BoardBroker.InvertFromToMove(modus, move.From, move.To);
            return new MoveContract { From = from, To = to };
        }).ToArray();

        return new CandidateAnalysisContract
        {
            Moves = moves,
            Value = candidate.Value,
            GameWinProbability = candidate.GameWinProbability,
            Loss = candidate.Loss,
            Played = candidate.Played
        };
    }

    private static GameAnalysisPayload CopyGame(GameAnalysisPayload game, DecisionAnalysisContract[] decisions)
    {
        return new GameAnalysisPayload
        {
            GameId = game.GameId,
            Modus = game.Modus,
            Version = game.Version,
            White = game.White,
            Black = game.Black,
            Decisions = decisions
        };
    }

    private static double? GetRatingChange(MatchHistoryResponseContract history, Guid playerId)
    {
        return history.Players.FirstOrDefault(player => player.PlayerId == playerId)?.RatingChange;
    }
}
