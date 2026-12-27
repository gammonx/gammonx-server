using System.Diagnostics;

using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Mars.NN;
using GammonX.Mars.NN.Features;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Generator;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Gen15;

internal sealed record Candidate(string Id, int[][] Moves, bool Terminal, float[] Features,
    int HardRank, double Hard, float[] Raw, int ExpertRank, double Expert, float[] Target);

internal sealed record Decision(int Game, int Turn, string Before, bool White, int[] Roll, string Phase,
    int Legal, int Duplicates, double Gap, string Reason, double SearchMs, Candidate[] Candidates, int Winner)
{
    internal double Regret => Candidates.Length == 0 ? 0 : Candidates[Winner].Expert - Candidates[0].Expert;
}

internal sealed class DecisionObserver(int game, INeuralEvalService net, Search search, Func<int, float> auditRoll,
    Action<Decision> record)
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
        var candidates = new Candidate[expert.Count];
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
            var candidate = new Candidate(id, moves, terminal, features, i + 1, raw.Equity,
                raw.Prediction ?? throw new InvalidDataException("Missing Hard prediction."), teacher.rank, teacher.item.Equity,
                teacher.item.Prediction ?? throw new InvalidDataException("Missing Expert prediction."));
            Check(candidate);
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

        void Save(string reason, double ms, Candidate[] rows, int winner)
        {
            var decision = new Decision(game, turn, before, white, [.. roll], phase, hard.Count, duplicates, gap, reason, ms, rows, winner);
            record(decision);
        }
    }

    internal static int Best(ReadOnlySpan<Candidate> rows, double tolerance)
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

    internal static void Check(Candidate candidate)
    {
        if (candidate.Features.Length != 216 || candidate.Features.Any(v => !float.IsFinite(v)))
        {
            throw new InvalidDataException("Invalid candidate features.");
        }

        Validate(candidate.Raw, candidate.Hard);
        Validate(candidate.Target, candidate.Expert);

        static void Validate(float[] p, double equity)
        {
            if (p.Length != 5 || p.Any(x => !float.IsFinite(x) || x < 0 || x > 1) ||
                p[2] > p[1] || p[1] > p[0] || p[4] > p[3] || p[3] > 1 - p[0] + 1e-6 ||
                !double.IsFinite(equity) || Math.Abs(RolloutPositionResult.Equity(p) - equity) > 1e-5)
            {
                throw new InvalidDataException("Invalid prediction or mover equity.");
            }
        }
    }
}
