using System.Reflection;
using System.Text.Json;

using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Train;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Batch;

/// <summary>Identifies one search stage and its files.</summary>
/// <param name="Plan">Absolute plan filename.</param>
/// <param name="Run">Absolute run directory.</param>
/// <param name="Stage">Stage requested by the operator.</param>
/// <param name="Trial">Optional training request.</param>
/// <param name="Match">Optional independent match.</param>
internal sealed record SearchBatchRequest(string Plan, string Run, string Stage, TrialRequest? Trial = null, MatchRequest? Match = null)
{
    /// <summary>Parses the noninteractive search subcommand.</summary>
    /// <param name="args">Complete command line excluding the executable.</param>
    /// <returns>A request with absolute paths.</returns>
    internal static SearchBatchRequest Parse(string[] args)
    {
        if (args is not ["search", "--plan", var plan, "--run", var run, "--stage", var stage, .. var rest] ||
            stage is not ("validate" or "smoke" or "pilot" or "prepare" or "trial" or "match") || (stage is not ("trial" or "match") && rest.Length != 0) ||
            string.IsNullOrWhiteSpace(run) || string.IsNullOrWhiteSpace(plan))
        {
            throw new ArgumentException("Usage: search --plan PATH --run DIR --stage validate|smoke|pilot|prepare|trial|match");
        }

        return new SearchBatchRequest(Path.GetFullPath(plan), Path.GetFullPath(run), stage,
            stage == "trial" ? TrialRequest.Parse(rest) : null, stage == "match" ? MatchRequest.Parse(rest) : null);
    }
}

/// <summary>Runs one bounded search stage without reading the interactive console.</summary>
internal static class SearchBatchCommand
{
    /// <summary>Verifies the checkpoint and runs a stage under an exclusive lease.</summary>
    /// <param name="args">Search subcommand and arguments.</param>
    /// <returns>Zero on success, 124 on cancellation, or one on failure.</returns>
    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var request = SearchBatchRequest.Parse(args);
            var plan = SearchBatchPlan.Read(request.Plan);
            if (plan.Execution.RemoteConsoleOnly && Environment.GetEnvironmentVariable("MARS_REMOTE_RUN") != "1")
            {
                throw new InvalidOperationException("Run on the designated training host with MARS_REMOTE_RUN=1.");
            }

            var model = Path.GetFullPath(plan.Parent.Path, Path.GetDirectoryName(request.Plan)!);
            var assembly = typeof(SearchBatchCommand).Assembly;
            var revision = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var identity = new SearchRunManifest(BatchFiles.Digest(request.Plan), BatchFiles.Digest(model), BatchFiles.Digest(NetModelMetadata.GetPath(model)),
                BatchFiles.Digest(Environment.ProcessPath!), revision ?? assembly.ManifestModule.ModuleVersionId.ToString(),
                Environment.MachineName, DateTimeOffset.UtcNow);
            if (identity.ModelHash != plan.Parent.Sha256 || identity.MetadataHash != plan.Parent.MetadataSha256 ||
                NetModelMetadata.ReadOrLegacy(model, GameModus.Backgammon) is not
                    { Architecture: NetArchitecture.B, OutputMode: GameOutcomeOutputMode.MonotonicCumulative, OutputCount: 5 })
            {
                throw new InvalidDataException("Parent checkpoint or metadata mismatch.");
            }

            Directory.CreateDirectory(request.Run);
            using var lease = File.Open(Path.Combine(request.Run, ".run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var manifest = BatchFiles.Bind(request.Run, identity);
            string budget = request.Stage == "match" ? "confirm" : request.Stage;
            var deadline = identity.StartedUtc.AddMinutes(plan.Limits.TaskMinutes[budget]);
            var cutoff = manifest.StartedUtc.AddHours(plan.Limits.RunHoursMax);
            var remaining = (deadline < cutoff ? deadline : cutoff) - DateTimeOffset.UtcNow
                - TimeSpan.FromSeconds(plan.Limits.ShutdownGraceSeconds);
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("Experiment budget exhausted.");
            }

            using var stop = new CancellationTokenSource(remaining);
            ConsoleCancelEventHandler cancel = (_, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                await ExecuteAsync(request, plan, model, stop);
                return 0;
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.Message, type = ex.GetType().Name }));
            return ex is OperationCanceledException ? 124 : 1;
        }
    }

    private static async Task ExecuteAsync(SearchBatchRequest request, SearchBatchPlan plan, string model, CancellationTokenSource stop)
    {
        var dir = Path.Combine(request.Run, request.Stage);
        Directory.CreateDirectory(dir);
        var done = Path.Combine(dir, "done.json");
        var report = Path.Combine(dir, request.Stage + ".json");
        var previous = request.Stage switch { "pilot" or "prepare" or "trial" or "match" => "smoke", "smoke" => "validate", _ => null };
        if (previous != null)
        {
            var prior = Path.Combine(request.Run, previous);
            Verify(Path.Combine(prior, "done.json"), Path.Combine(prior, previous + ".json"));
        }

        request.Match?.Bind(dir);
        if (request.Trial is { } trial)
        {
            var source = trial.ImportRun ?? request.Run;
            var origin = BatchFiles.Load<SearchRunManifest>(Path.Combine(source, "manifest.json"));
            if (origin.PlanHash != BatchFiles.Digest(request.Plan) || origin.ModelHash != plan.Parent.Sha256 ||
                origin.MetadataHash != plan.Parent.MetadataSha256)
            {
                throw new InvalidDataException("Imported plan or teacher differs.");
            }

            string manifest = BatchFiles.Digest(Path.Combine(source, "prepare", "datasets.json"));
            var identity = new { trial.Recipe, trial.Name, source, manifest, trial.Exercise };
            BatchFiles.Pin(dir, "identity.json", identity);
        }

        if (File.Exists(done))
        {
            Verify(done, report);
            Console.WriteLine($"Already complete: {request.Stage}");
            return;
        }

        try
        {
            TorchSharp.torch.set_num_threads(1);
            using var net = TorchSharpEvalServiceFactory.Create(GameModus.Backgammon, model, TorchSharp.torch.CPU, 128);
            await net.StartAsync(stop.Token);
            try
            {
                if (request.Stage == "validate")
                {
                    var result = await net.PredictBatchAsync([new float[216]], stop.Token);
                    if (result.Single().Length != 5 || result.Single().Any(x => !float.IsFinite(x)))
                    {
                        throw new InvalidDataException("Invalid network outputs.");
                    }

                    BatchFiles.Save(report, new { features = 216, outputs = 5, backend = "TorchSharp CPU", plan.Seeds, plan.Search, plan.Limits });
                }
                else if (request.Match != null)
                {
                    var result = await request.Match.RunAsync(dir, stop.Token);
                    BatchFiles.Save(report, result);
                }
                else if (request.Trial != null)
                {
                    var result = await SearchTrial.RunAsync(request, plan, model, net, stop.Token);
                    BatchFiles.Save(report, result);
                }
                else if (request.Stage == "prepare")
                {
                    var options = plan.Preparation ?? throw new InvalidDataException("Missing preparation settings.");
                    var builder = new SearchDatasetBuilder(plan, options, dir);
                    var datasets = await builder.BuildAsync(model, net, stop);
                    BatchFiles.Save(Path.Combine(dir, "datasets.json"), datasets);
                    BatchFiles.Save(report, new { datasets = BatchFiles.Digest(Path.Combine(dir, "datasets.json")) });
                }
                else
                {
                    var pilot = new SearchCapture(plan, dir, request.Stage == "smoke");
                    await pilot.RunAsync(model, net, stop);
                }
            }
            finally
            {
                await net.StopAsync(CancellationToken.None);
            }

            stop.Token.ThrowIfCancellationRequested();
            BatchFiles.Save(done, BatchFiles.Digest(report));
            Console.WriteLine($"Verified {request.Stage}: {report}");
        }
        catch (Exception ex)
        {
            BatchFiles.Save(Path.Combine(dir, $"failure-{DateTime.UtcNow.Ticks}.json"), new { request.Stage, ex.Message, utc = DateTimeOffset.UtcNow });
            throw;
        }
    }

    private static void Verify(string marker, string report)
    {
        if (BatchFiles.Load<string>(marker) != BatchFiles.Digest(report))
        {
            throw new InvalidDataException($"Stale report: {report}");
        }

        if (Path.GetFileName(report) == "prepare.json")
        {
            DatasetManifest.Open(Path.GetDirectoryName(report)!);
        }
        else if (Path.GetFileName(report) == "trial.json")
        {
            var result = BatchFiles.Load<JsonElement>(report);
            var output = DatasetManifest.Resolve(Path.GetDirectoryName(report)!, result.GetProperty("selected").GetString()!);
            if (BatchFiles.Digest(output) != result.GetProperty("result").GetProperty("weights").GetString() ||
                BatchFiles.Digest(NetModelMetadata.GetPath(output)) != result.GetProperty("metadata").GetString())
            {
                throw new InvalidDataException("Published student changed.");
            }
        }
        else if (Path.GetFileName(report) is "smoke.json" or "pilot.json")
        {
            var digest = BatchFiles.Load<JsonElement>(report).GetProperty("timings").GetProperty("shardIndex").GetString();
            if (digest != SearchCapture.ShardIndex(Path.GetDirectoryName(report)!, true))
            {
                throw new InvalidDataException("Shard index changed.");
            }
        }
    }
}
