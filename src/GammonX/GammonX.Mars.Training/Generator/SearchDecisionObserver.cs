using System.Diagnostics;

using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Mars.NN;
using GammonX.Mars.NN.Features;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Sidecars;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

/// <summary>Observes an independent search without changing the self-play move.</summary>
/// <param name="game">Source game ordinal.</param>
/// <param name="net">Frozen network used by the game.</param>
/// <param name="search">Selection and tie settings.</param>
/// <param name="auditRoll">Deterministic audit draw for an eligible turn.</param>
/// <param name="record">Receives the decision snapshot.</param>
internal sealed class SearchDecisionObserver(int game, INeuralEvalService net, SearchPolicyOptions search, Func<int, float> auditRoll,
    Action<SearchDecision> record)
{
    private readonly RaceFeature _race = new();
    private readonly IBoardService _boards = BoardServiceFactory.Create(GameModus.Backgammon);
    private readonly SelectiveTwoPlyOptions _policy = new()
    {
        Enabled = true,
        MaximumCandidates = search.PilotTopK,
        MaximumOnePlyGap = search.PilotGapMax,
        FullSearchAuditProbability = (float)search.AuditProbability
    };

    /// <summary>Evaluates selected moves on board copies before the game advances.</summary>
    /// <param name="board">Position on roll.</param>
    /// <param name="evaluation">Evaluation service for the mover.</param>
    /// <param name="white">Whether White is on roll.</param>
    /// <param name="turn">Absolute turn number.</param>
    /// <param name="roll">Expanded dice.</param>
    /// <param name="hard">One-ply results ranked by equity.</param>
    /// <param name="token">Cancels the search.</param>
    /// <returns>A task completing after recording the decision.</returns>
    internal async Task ObserveAsync(IBoardModel board, IFeatureEvalService evaluation, bool white, int turn,
        int[] roll, FinalEvalResultModels hard, CancellationToken token)
    {
        string before = PositionId.Encode(board, white);
        string phase = !_race.Eval(board, white) ? "contact" :
            (white ? board.BearOffCountWhite : board.BearOffCountBlack) > 0 ? "bearoff" : "race";
        double gap = hard.Count < 2 ? 0 : hard[0].Equity - hard[1].Equity;
        int duplicates = _boards.GetLegalMoveSequences(board, white, roll).Length - hard.Count;
        if (duplicates < 0)
        {
            throw new InvalidDataException("Inconsistent legal move counts.");
        }

        if (hard.Count < 2)
        {
            Save(hard.Count == 0 ? "pass" : "forced", 0, [], 0);
            return;
        }

        var policy = SelectiveTwoPlyPolicy.Select(hard.Count, gap, auditRoll(turn), _policy);
        if (!policy.ShouldEvaluate)
        {
            Save("skip", 0, [], 0);
            return;
        }

        var request = new FeatureEvalOptions
        {
            BoardContract = board.ToContract(false),
            IsWhite = white,
            TurnNumber = turn,
            ContactWeights = EvalWeights.GetContactWeights(GameModus.Backgammon),
            BotLevel = BotLevel.Expert,
            Candidates = hard.Take(policy.CandidateCount).Select(h => h.MoveSequence).ToArray()
        };
        long start = Stopwatch.GetTimestamp();
        var expert = await evaluation.EvalMoveSequenceCandidatesAsync(request, token);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (expert.Count != policy.CandidateCount)
        {
            throw new InvalidDataException("Incomplete Expert results.");
        }

        // Expert order may differ. Join by the resulting board, never rank.
        var targets = expert.Select((item, i) => (item, rank: i + 1)).ToDictionary(
            x => PositionId.Encode(Apply(x.item), !white));
        var candidates = new SearchCandidate[expert.Count];
        for (int i = 0; i < candidates.Length; i++)
        {
            var raw = hard[i];
            var after = Apply(raw);
            string id = PositionId.Encode(after, !white);
            if (!targets.Remove(id, out var teacher))
            {
                throw new InvalidDataException("Missing or duplicate candidate.");
            }

            var features = net.ExtractFeatures(raw.EvalResult, after, white);
            var moves = raw.MoveSequence.Moves.Select(m => new[] { m.From, m.To }).ToArray();
            bool terminal = after.BearOffCountWhite == after.WinConditionCount || after.BearOffCountBlack == after.WinConditionCount;
            var candidate = new SearchCandidate(id, moves, terminal, features, i + 1, raw.Equity,
                raw.Prediction ?? throw new InvalidDataException("Missing Hard prediction."), teacher.rank, teacher.item.Equity,
                teacher.item.Prediction ?? throw new InvalidDataException("Missing Expert prediction."));
            try
            {
                Check(candidate);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"Game {game}, turn {turn}, afterstate {id}: {error.Message}", error);
            }
            candidates[i] = candidate;
        }

        Save(policy.Reason == SelectiveTwoPlyReason.Audit ? "audit" : "topK", elapsed, candidates,
            Best(candidates, search.TieTolerance));

        IBoardModel Apply(FinalEvalResultModel item)
        {
            var copy = board.DeepClone();
            foreach (var move in item.MoveSequence.Moves)
            {
                _boards.MoveCheckerTo(copy, move.From, move.To, white);
            }

            return copy;
        }

        void Save(string reason, double ms, SearchCandidate[] rows, int winner)
        {
            var decision = new SearchDecision(game, turn, before, white, [.. roll], phase, hard.Count, duplicates, gap, reason, ms, rows, winner);
            record(decision);
        }
    }

    /// <summary>Prefers the original winner within tolerance, then the smallest tied Position ID.</summary>
    /// <param name="rows">Nonempty alternatives in one-ply rank order.</param>
    /// <param name="tolerance">Maximum deficit considered a tie.</param>
    /// <returns>Zero-based index of the selected alternative.</returns>
    internal static int Best(ReadOnlySpan<SearchCandidate> rows, double tolerance)
    {
        double max = rows[0].Expert;
        foreach (var row in rows)
        {
            max = Math.Max(max, row.Expert);
        }

        if (max - rows[0].Expert <= tolerance)
        {
            return 0;
        }

        int best = -1;
        for (int i = 1; i < rows.Length; i++)
        {
            if (max - rows[i].Expert <= tolerance && (best < 0 || string.CompareOrdinal(rows[i].Id, rows[best].Id) < 0))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>Checks feature dimensions, cumulative probabilities and equity agreement.</summary>
    /// <param name="candidate">Searched afterstate to validate.</param>
    internal static void Check(SearchCandidate candidate)
    {
        if (candidate.Features.Length != 216 || candidate.Features.Any(v => !float.IsFinite(v)))
        {
            throw new InvalidDataException("Invalid candidate features.");
        }

        Validate("Hard", candidate.Raw, candidate.Hard);
        Validate("Expert", candidate.Target, candidate.Expert);

        static void Validate(string source, float[] p, double equity)
        {
            if (p.Length != 5 || p.Any(x => !float.IsFinite(x) || x < 0 || x > 1) ||
                !double.IsFinite(equity) || Math.Abs(RolloutPositionResult.Equity(p) - equity) > 1e-5)
            {
                throw new InvalidDataException($"Invalid {source} vector [{string.Join(",", p)}] for equity {equity:R}.");
            }

            // Opponent probabilities are complemented and averaged before conversion to float.
            // Keep the teacher output intact and use the same hierarchy tolerance as Mars validation.
            if (p[2] > p[1] || p[1] > p[0] || p[4] > p[3] || p[3] > 1d - p[0] + GameOutcomeConstraintValidator.DefaultTolerance)
            {
                var report = GameOutcomeConstraintValidator.Validate(p);
                if (!report.IsValid)
                {
                    throw new InvalidDataException($"Invalid {source} hierarchy [{string.Join(",", p)}] for equity {equity:R}.");
                }

                Console.WriteLine($"{source} hierarchy within tolerance: [{string.Join(",", p)}], equity {equity:R}.");
            }
        }
    }
}
