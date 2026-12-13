using GammonX.Engine.Models;

using GammonX.Mars.NN.Analysis;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Mars.Server.Contracts;

/// <summary>
/// Maps game analyses to their response contract.
/// </summary>
internal static class GameAnalysisMapping
{
    /// <summary>
    /// Converts a game analysis into its response payload.
    /// </summary>
    /// <param name="analysis">The analysis to convert.</param>
    /// <returns>The response payload.</returns>
    public static GameAnalysisPayload ToPayload(this GameAnalysis analysis)
    {
        return new GameAnalysisPayload
        {
            GameId = analysis.GameId,
            Modus = analysis.Modus,
            Version = analysis.Version,
            White = analysis.White,
            Black = analysis.Black,
            Decisions = analysis.Decisions.Select(ToContract).ToArray(),
        };
    }

    private static DecisionAnalysisContract ToContract(DecisionAnalysis decision)
    {
        var contract = new DecisionAnalysisContract
        {
            TurnIndex = decision.Record.TurnIndex,
            IsWhite = decision.Record.IsWhite,
            Counted = decision.IsCounted,
            Class = decision.Class,
            Loss = decision.Loss,
            MwcLoss = decision.MwcLoss,
        };

        if (decision is CheckerDecisionAnalysis checker)
        {
            contract.Kind = DecisionKind.Checker;
            contract.Dice = checker.Decision.Dice;
            contract.Luck = checker.Luck;
            var includeReplay = checker.IsCounted && checker.Class is DecisionClass.Error or DecisionClass.Blunder;
            contract.BoardBefore = includeReplay ? checker.Decision.Board : null;
            var playedSequence = includeReplay ? checker.Decision.PlayedSequence : null;
            contract.Candidates = checker.Candidates.Select(candidate => ToContract(candidate, playedSequence)).ToArray();
        }
        else if (decision is CubeDecisionAnalysis cube)
        {
            contract.Kind = DecisionKind.Cube;
            contract.Action = cube.Decision.Action;
            contract.BestAction = cube.BestAction;
            contract.Cube = new CubeEquitiesContract
            {
                NoDouble = cube.Evaluation.NoDouble,
                DoubleTake = cube.Evaluation.DoubleTake,
                DoublePass = cube.Evaluation.DoublePass,
                Take = cube.Evaluation.Take,
                Pass = cube.Evaluation.Pass,
            };
        }

        return contract;
    }

    private static CandidateAnalysisContract ToContract(CandidateAnalysis candidate, MoveSequenceModel? playedSequence)
    {
        // Ranking deduplicates by final position, so an equivalent candidate can have a different move order.
        var moves = candidate.IsPlayed && playedSequence != null ? playedSequence : candidate.Moves;
        return new CandidateAnalysisContract
        {
            Moves = ToContract(moves),
            Value = candidate.Value,
            GameWinProbability = candidate.GameWinProbability,
            Loss = candidate.Loss,
            Played = candidate.IsPlayed,
        };
    }

    private static MoveContract[] ToContract(MoveSequenceModel sequence)
    {
        return sequence.Moves.Select(move => new MoveContract { From = move.From, To = move.To }).ToArray();
    }
}
