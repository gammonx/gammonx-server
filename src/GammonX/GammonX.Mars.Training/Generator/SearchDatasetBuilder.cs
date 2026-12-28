using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

using GammonX.Engine.Services;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Sidecars;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

/// <summary>Freezes independent game streams and publishes only verified training recipes.</summary>
/// <param name="plan">Teacher and frozen policy.</param>
/// <param name="options">Preparation quotas and distinct game seeds.</param>
/// <param name="directory">Isolated preparation directory.</param>
internal sealed class SearchDatasetBuilder(SearchBatchPlan plan, DatasetOptions options, string directory)
{
    private readonly SearchPools _pools = new(plan.Search, plan.Seeds.Sampling);
    private readonly Dictionary<string, double> _seconds = [];
    private readonly Dictionary<string, Dictionary<string, int>> _quotas = [];

    /// <summary>Builds or resumes holdouts, training capture and independent replay.</summary>
    /// <param name="model">Teacher weights path.</param>
    /// <param name="net">Started CPU evaluator.</param>
    /// <param name="stop">Deadline and cancellation source.</param>
    /// <returns>Manifest of validated artifacts, including any quota shortfall.</returns>
    internal async Task<DatasetManifest> BuildAsync(string model, BatchedNeuralEvalService net, CancellationTokenSource stop)
    {
        var rows = _pools.Rows;
        var token = stop.Token;
        await Capture("validation", options.Validation * 4, d => _pools.Holdout("validation", d),
            () => rows["validation"].Count == options.Validation);
        RequireCount(rows["validation"].Count, options.Validation);
        SearchExport.Write(Path.Combine(directory, "training.val.csv"), rows["validation"], token);

        using (var file = File.Create(Path.Combine(directory, "benchmark.jsonl.gz")))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new StreamWriter(zip))
        {
            await Capture("benchmark", options.Benchmark * 4, d =>
            {
                if (_pools.Holdout("benchmark", d))
                {
                    writer.WriteLine(JsonSerializer.Serialize(d, SearchBatchPlan.Json));
                }
            }, () => _pools.Benchmark == options.Benchmark);
        }

        RequireCount(_pools.Benchmark, options.Benchmark);
        await Capture("train", options.Train, d => _pools.Train("train", d), () => false);
        var randomGoal = Math.Min(options.Goal, rows["hard"].Count);
        if (options.ExtraRandom > 0 && randomGoal > rows["random"].Count)
        {
            await Capture("random", options.ExtraRandom, d => _pools.Train("random", d),
                () => rows["random"].Count >= randomGoal);
        }

        var timer = Stopwatch.StartNew();
        await ReplayAsync(net, token);
        _seconds["replay"] = timer.Elapsed.TotalSeconds;
        timer.Restart();
        int feasible = _pools.CommonSize(options.Goal);
        int count = feasible >= options.Minimum ? feasible : 0;
        if (count > 0)
        {
            Export("random", rows["random"].Take(count));
            Export("hard", rows["hard"].Take(count));
            Export("mixed", rows["hard"].Take(count / 2)
                .Concat(rows["agreement"].Take(count * 15 / 100))
                .Concat(rows["random"].Take(count / 10))
                .Concat(rows["replay"].Take(count / 4)));
        }

        _seconds["export"] = timer.Elapsed.TotalSeconds;
        var quality = JsonSerializer.SerializeToElement(new
        {
            options, plan.Search, feasible, shortfall = count == 0, seconds = _seconds,
            counts = _pools.Counts, pools = rows.ToDictionary(x => x.Key, x => x.Value.Count),
            quotas = _quotas, pairs = rows["hard"].Count / 2, prohibitedOverlap = 0,
            validationHash = BatchFiles.Digest(Path.Combine(directory, "training.val.csv"))
        }, SearchBatchPlan.Json);
        var files = new Dictionary<string, string>();
        foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetFileName(path) is "prepare.json" or "datasets.json" or "done.json" ||
                Path.GetFileName(path).StartsWith("failure-", StringComparison.Ordinal) || path.EndsWith(".tmp", StringComparison.Ordinal))
            {
                continue;
            }

            string relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            files[relative] = BatchFiles.Digest(path);
        }

        return new DatasetManifest(plan.Parent.Sha256, plan.Parent.MetadataSha256, count,
            options.Validation, options.Benchmark, files, quality);

        async Task Capture(string stream, int budget, Action<SearchDecision> consume, Func<bool> complete)
        {
            var path = Path.Combine(directory, stream);
            Directory.CreateDirectory(path);
            var settings = plan with
            {
                Seeds = plan.Seeds with { Pilot = options.Seeds[stream] },
                Search = stream == "train" ? plan.Search : plan.Search with { AuditProbability = 1 },
                Limits = plan.Limits with { ShardGames = options.ShardGames, PilotDecisions = budget }
            };
            var capture = new SearchCapture(settings, path, false, consume, complete);
            var time = Stopwatch.StartNew();
            Console.WriteLine($"Starting {stream} up to {budget} eligible decisions");
            await capture.RunAsync(model, net, stop);
            _seconds[stream] = time.Elapsed.TotalSeconds;
            Console.WriteLine($"Completed {stream} in {_seconds[stream]:F1}s");
        }

        void Export(string recipe, IEnumerable<SearchRow> source)
        {
            var selected = source.ToArray();
            RequireCount(selected.Length, count);
            _quotas[recipe] = selected.GroupBy(r => r.Source).ToDictionary(g => g.Key, g => g.Count());
            SearchExport.Write(Path.Combine(directory, recipe, "training.csv"), selected, token);
        }
    }

    private async Task ReplayAsync(BatchedNeuralEvalService net, CancellationToken token)
    {
        var dir = Path.Combine(directory, "replay");
        Directory.CreateDirectory(dir);
        var opening = PositionId.Encode(BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(), true);
        var player = new SelfPlayEntry(net, BotLevel.Hard);
        var extractor = FeatureVectorExtractorFactory.Create(GameModus.Backgammon);
        int seen = 0;
        for (int game = 0; seen < options.Replay; game++)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(dir, $"{game:D8}.json");
            if (!File.Exists(path + ".sha256"))
            {
                var dice = new RolloutDice(options.Seeds["replay"], opening, game);
                var recorder = new SelfPlayRecorder(extractor, net, options.Lambda);
                var runner = new SelfPlayRunner(recorder, GameModus.Backgammon, player);
                var turns = await runner.RecordReplayAsync(dice, dice.Roll(1, 2)[0] == 1, token);
                BatchFiles.Save(path, turns);
                BatchFiles.Save(path + ".sha256", BatchFiles.Digest(path));
            }

            if (BatchFiles.Load<string>(path + ".sha256") != BatchFiles.Digest(path))
            {
                throw new InvalidDataException("Damaged TD replay game.");
            }

            var saved = BatchFiles.Load<ReplayTurn[]>(path);
            if (saved.Length == 0 || !saved[^1].Position.IsTerminal)
            {
                throw new InvalidDataException("Incomplete TD replay game.");
            }

            foreach (var turn in saved)
            {
                _pools.Replay(game, turn);
            }

            seen += saved.Length;
            if (game % 100 == 0)
            {
                Console.WriteLine($"Replay games {game + 1}, turns {seen}");
            }
        }
    }

    private static void RequireCount(int actual, int expected)
    {
        if (actual != expected)
        {
            throw new InvalidDataException($"Expected {expected} rows, found {actual}.");
        }
    }
}
