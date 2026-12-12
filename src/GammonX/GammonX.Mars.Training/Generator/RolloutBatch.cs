using System.Diagnostics;
using System.Text.Json;

using GammonX.Engine.Services;

using GammonX.Mars.NN;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Sidecars;

using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

internal sealed record RolloutPositionResult(
    int GameId, 
    string PositionId, 
    bool IsRace, 
    int Attempts, 
    int Completed,
    int TurnLimitExits, 
    int SingleWins, 
    int GammonWins, 
    int BackgammonWins, 
    int SingleLosses, 
    int GammonLosses,
    int BackgammonLosses, 
    double RawEquity, 
    double? RolloutEquity, 
    double? EquityStandardError, 
    float[]? Labels)
{
    public bool IncludedInTraining => Completed == Attempts && Completed > 0;

    internal static RolloutPositionResult From(RolloutSnapshot snapshot, RolloutCounts counts)
    {
        int w = counts.GetCount(GameResult.Single);
        int wg = counts.GetCount(GameResult.Gammon);
        int wb = counts.GetCount(GameResult.Backgammon);
        int l = counts.GetCount(GameResult.LostSingle);
        int lg = counts.GetCount(GameResult.LostGammon);
        int lb = counts.GetCount(GameResult.LostBackgammon);
        int n = counts.Completed;
        int sum = w - l + 2 * (wg - lg) + 3 * (wb - lb);
        double? mean = n > 0 ? (double)sum / n : null;
        double sumSquared = w + l + 4 * (wg + lg) + 9 * (wb + lb);
        double? se = n > 1 ? Math.Sqrt(Math.Max(0, sumSquared - (double)sum * sum / n) / (n - 1) / n) : null;
        float[]? labels = n == 0 ? null : counts.GetLabels();
        
        if (labels != null && (!GameOutcomeConstraintValidator.Validate(labels).IsValid || Math.Abs(Equity(labels) - mean!.Value) > 1e-6))
        {
            throw new InvalidDataException($"Outcome counts and labels disagree for {snapshot.PositionId}.");
        }
       
        return new(
            snapshot.GameId, 
            snapshot.PositionId, 
            snapshot.IsRace, n + counts.Unfinished, 
            n,
            counts.Unfinished, 
            w, 
            wg, 
            wb, 
            l, 
            lg, 
            lb, 
            Equity(snapshot.RawPrediction), 
            mean, 
            se, 
            labels);
    }

    internal static double Equity(float[] p)
    {
        return 2d * p[0] - 1 + p[1] + p[2] - p[3] - p[4];
    }
}

internal static class RolloutBatch
{

    internal static async Task RunAsync(
        RolloutSample sample, 
        string sampleHash, 
        INeuralEvalService net,
        int workers, 
        int trials, 
        int validationPercent, 
        string output, 
        Action<string> progress)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(trials);
        ArgumentOutOfRangeException.ThrowIfNegative(validationPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(validationPercent, 99);
        
        output = Path.GetFullPath(output);
        if (Directory.Exists(output) || File.Exists(output))
        {
            throw new IOException($"Output already exists: {output}");
        }

        var model = new SelfPlayEntry(net, BotLevel.Hard);
        var weights = EvalWeights.GetContactWeights(GameModus.Backgammon);
        var results = new RolloutPositionResult[sample.Positions.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = workers };
        var timer = Stopwatch.StartNew();
        int done = 0;
        
        await Parallel.ForEachAsync(Enumerable.Range(0, results.Length), options, async (i, token) =>
        {
            var p = sample.Positions[i];
            var board = PositionId.Decode(p.PositionId, p.NextIsWhite);
            var counts = await PositionRollout.RunAsync(board, p.NextIsWhite, p.CompletedTurns,
                model, weights, sample.Seed, trials, token);
            var result = RolloutPositionResult.From(p, counts);
            if (result.Attempts != trials)
            {
                throw new InvalidDataException($"Incorrect number of trials for {p.PositionId}.");
            }
            
            results[i] = result;
            
            progress($"Finished {Interlocked.Increment(ref done)}/{results.Length}: {p.PositionId}, {result.Completed}/{trials} completed.");
        });
        
        timer.Stop();

        int completed = results.Sum(r => r.Completed);
        var phases = results.GroupBy(r => r.IsRace).Select(group =>
        {
            var included = group.Where(r => r.IncludedInTraining).ToArray();
            return new { Phase = group.Key ? "Race" : "Contact", Positions = group.Count(),
                FullySampled = included.Length, MeanAbsoluteEquityDifference = included.Length == 0 ? (double?)null
                    : included.Average(r => Math.Abs(r.RawEquity - r.RolloutEquity!.Value)) };
        });
        
        var included = sample.Positions.Zip(results).Where(pair => pair.Second.IncludedInTraining).ToArray();
        
        // Each snapshot has a distinct source game. Hash its seed-derived game ID for an independent split.
        var validation = included.GroupBy(p => p.First.IsRace).SelectMany(group => group
            .OrderBy(p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.ASCII.GetBytes(FormattableString.Invariant($"{sample.Seed}/{p.First.GameId}")))), StringComparer.Ordinal)
            .Take((int)Math.Round(group.Count() * (validationPercent / 100d), MidpointRounding.AwayFromZero)))
            .Select(p => p.First.GameId).ToHashSet();
        
        if (validationPercent > 0 && (validation.Count == 0 || validation.Count == included.Length))
        {
            throw new InvalidDataException("Too few fully sampled boards for the requested validation split.");
        }
        
        var report = new
        {
            sample.Checkpoint, sample.CheckpointSha256, sample.MetadataSha256, SampleSha256 = sampleHash,
            sample.Seed, Policy = "Mars greedy 1-ply, both sides, cubeless", TrialsPerPosition = trials,
            Workers = workers, BuildId = typeof(RolloutBatch).Assembly.ManifestModule.ModuleVersionId,
            Attempts = results.Sum(r => r.Attempts), Completed = completed, TurnLimitExits = results.Sum(r => r.TurnLimitExits),
            TrainingRows = included.Length - validation.Count, ValidationRows = validation.Count, ValidationPercent = validationPercent, ValidationGameIds = validation.Order(), RolloutWallSeconds = timer.Elapsed.TotalSeconds,
            CompletedPerSecond = completed / timer.Elapsed.TotalSeconds, Phases = phases, Positions = results
        };

        // Publish the report and validated CSV together, preserving an existing result on a concurrent run.
        string staging = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            WriteSubset("training.csv", included.Where(p => !validation.Contains(p.First.GameId)).ToArray());
            if (validationPercent > 0)
            {
                WriteSubset("training.val.csv", included.Where(p => validation.Contains(p.First.GameId)).ToArray());
            }
            await using (var stream = File.Create(Path.Combine(staging, "report.json")))
            {
                await JsonSerializer.SerializeAsync(stream, report, new JsonSerializerOptions { WriteIndented = true });
            }
            Directory.Move(staging, output);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
        }

        void WriteSubset(string name, (RolloutSnapshot First, RolloutPositionResult Second)[] subset)
        {
            var rows = subset.Select(pair =>
            {
                var p = pair.First;
                var original = new TrajectoryPosition(p.CompletedTurns, p.MoverIsWhite, p.Features, p.RawPrediction);
                return new TrainingDataRow(Guid.Empty, original, pair.Second.Labels!);
            }).ToArray();
            var path = Path.Combine(staging, name);
            TrainingCsvWriter.Write(path, GameModus.Backgammon, rows, 216);
            VerifyTrainingCsv(path, subset);
        }
    }

    internal static void VerifyTrainingCsv(string path, (RolloutSnapshot First, RolloutPositionResult Second)[] included)
    {
        string binary = path + ".verify.bin";
        try
        {
            var (width, rowCount, header) = BinaryBatchEnumerator.ScanCsvAndConvertToBinary(path, binary, 5);
            WellKnownCsvHeaders.ValidateTrainingHeader(header, 5, 216);
            if (width != 216 || rowCount != included.Length)
            {
                throw new InvalidDataException("Unexpected batch CSV dimensions.");
            }

            using var reader = new BinaryReader(File.OpenRead(binary));
            foreach (var (snapshot, result) in included)
            {
                foreach (float expected in snapshot.Features)
                {
                    float value = reader.ReadSingle();
                    if (!float.IsFinite(value) || Math.Abs(value - expected) > 5.1e-6 * Math.Max(1, Math.Abs(expected)))
                    {
                        throw new InvalidDataException($"Exported feature mismatch for {snapshot.PositionId}.");
                    }
                }
                var labels = new float[5];
                for (int head = 0; head < labels.Length; head++)
                {
                    labels[head] = reader.ReadSingle();
                    if (Math.Abs(labels[head] - result.Labels![head]) > 5.1e-7)
                    {
                        throw new InvalidDataException($"Exported label mismatch for {snapshot.PositionId}.");
                    }
                }
                // The training writer serializes six significant digits.
                if (!GameOutcomeConstraintValidator.Validate(labels, 1.1e-6).IsValid ||
                    Math.Abs(RolloutPositionResult.Equity(labels) - result.RolloutEquity!.Value) > 3.1e-6)
                {
                    throw new InvalidDataException($"Exported equity mismatch for {snapshot.PositionId}.");
                }
            }
        }
        finally
        {
            File.Delete(binary);
        }
    }
}
