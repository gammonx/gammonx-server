using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Gen15;

internal sealed record Parent(string Path, string Sha256, string MetadataSha256, string Architecture, string OutputMode);
internal sealed record Seeds(int Pilot, int Sampling);
internal sealed record Rules(string RequiredBranch, bool RemoteConsoleOnly, bool PreserveExistingModelsAndData,
    bool ArchitectureChangeRequiresUserApproval, bool CsvChangeRequiresUserApproval, bool SeparateServerCommitPerStep);
internal sealed record Limits(int PilotDecisions, int ShardGames, int WorkersMax, int StallMinutes, int RunHoursMax,
    int FreeGiBReserve, int ShutdownGraceSeconds, Dictionary<string, int> TaskMinutes);
internal sealed record Search(double PilotGapMax, int PilotTopK, double AuditProbability, double[] PolicyGaps,
    int[] PolicyTopK, double MinRegretRecall, double TieTolerance, double HardMin, double AgreementDeltaMin);
internal sealed record PilotPlan(int SchemaVersion, string Experiment, string Game, Parent Parent, Rules Execution,
    Limits Limits, Search Search, Seeds Seeds)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static PilotPlan Read(string path)
    {
        var plan = JsonSerializer.Deserialize<PilotPlan>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Empty plan.");
        plan.Validate();
        return plan;
    }

    internal void Validate()
    {
        if (SchemaVersion != 2 || Experiment != "gen15" || Game != "Backgammon" ||
            Parent.Architecture != "B" || Parent.OutputMode != "MonotonicCumulative" ||
            Execution is not { RequiredBranch: "default-gen15-experiment", RemoteConsoleOnly: true,
                PreserveExistingModelsAndData: true, ArchitectureChangeRequiresUserApproval: true,
                CsvChangeRequiresUserApproval: true, SeparateServerCommitPerStep: true })
        {
            throw new InvalidDataException("Expected gen15 v2 Backgammon plan and compatibility rules.");
        }

        if (Limits.PilotDecisions < 1 || Limits.ShardGames < 1 || Limits.WorkersMax is < 1 or > 8 ||
            Limits.StallMinutes < 1 || Limits.FreeGiBReserve < 1 || Limits.RunHoursMax < 1 ||
            Limits.ShutdownGraceSeconds < 1 || new[] { "validate", "smoke", "pilot" }.Any(stage =>
                !Limits.TaskMinutes.TryGetValue(stage, out int minutes) || minutes is <= 0 or > 285 ||
                minutes * 60 <= Limits.ShutdownGraceSeconds))
        {
            throw new InvalidDataException("Invalid resource or time limits.");
        }

        if (Search.AuditProbability is <= 0 or > 1 || Search.PilotTopK < 2 || Search.PilotGapMax < 0 ||
            Search.PolicyGaps.Length == 0 || Search.PolicyTopK.Length == 0 || Search.PolicyGaps.Any(g => g < 0) ||
            Search.PolicyTopK.Any(k => k < 2) || Search.MinRegretRecall is <= 0 or > 1 ||
            Search.TieTolerance is < 0 or > 0.00001 || Search.HardMin <= Search.TieTolerance ||
            Search.AgreementDeltaMin <= 0)
        {
            throw new InvalidDataException("Invalid search policy.");
        }
    }
}

internal sealed record BatchRequest(string Plan, string Run, string Stage)
{
    internal static BatchRequest Parse(string[] args)
    {
        if (args is not ["gen15", "--plan", var plan, "--run", var run, "--stage", var stage] ||
            stage is not ("validate" or "smoke" or "pilot") ||
            string.IsNullOrWhiteSpace(run) || string.IsNullOrWhiteSpace(plan))
        {
            throw new ArgumentException("Usage: gen15 --plan PATH --run DIR --stage validate|smoke|pilot");
        }

        return new BatchRequest(Path.GetFullPath(plan), Path.GetFullPath(run), stage);
    }
}

internal sealed record RunManifest(string PlanHash, string ModelHash, string MetadataHash, string BinaryHash,
    string Revision, string Host, DateTimeOffset StartedUtc);

internal static class BatchCommand
{
    internal static string Digest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    internal static void Save<T>(string path, T value)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, PilotPlan.Json));
        File.Move(temp, path, true);
    }

    internal static T Load<T>(string path)
    {
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), PilotPlan.Json)
            ?? throw new InvalidDataException($"Empty file: {path}");
    }

    internal static RunManifest Bind(string folder, RunManifest expected)
    {
        var path = Path.Combine(folder, "manifest.json");
        if (!File.Exists(path))
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any(p => Path.GetFileName(p) != ".run.lock"))
            {
                throw new InvalidDataException("Refusing unrecognized run directory.");
            }

            Save(path, expected);
            return expected;
        }

        var previous = Load<RunManifest>(path);
        if (previous != (expected with { StartedUtc = previous.StartedUtc }))
        {
            throw new InvalidDataException("Run identity changed. Use a new run directory.");
        }

        return previous;
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var request = BatchRequest.Parse(args);
            if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MARS_REMOTE_RUN") != "1")
            {
                throw new InvalidOperationException("Run on the Linux training host with MARS_REMOTE_RUN=1.");
            }

            var plan = PilotPlan.Read(request.Plan);
            var model = Path.GetFullPath(plan.Parent.Path, Path.GetDirectoryName(request.Plan)!);
            var assembly = typeof(BatchCommand).Assembly;
            var revision = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var identity = new RunManifest(Digest(request.Plan), Digest(model), Digest(NetModelMetadata.GetPath(model)),
                Digest(Environment.ProcessPath!), revision ?? assembly.ManifestModule.ModuleVersionId.ToString(),
                Environment.MachineName, DateTimeOffset.UtcNow);
            if (identity.ModelHash != plan.Parent.Sha256 || identity.MetadataHash != plan.Parent.MetadataSha256 ||
                NetModelMetadata.ReadOrLegacy(model, GameModus.Backgammon) is not
                    { Architecture: NetArchitecture.B, OutputMode: GameOutcomeOutputMode.MonotonicCumulative, OutputCount: 5 })
            {
                throw new InvalidDataException("Parent checkpoint or metadata mismatch.");
            }

            Directory.CreateDirectory(request.Run);
            using var lease = File.Open(Path.Combine(request.Run, ".run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var manifest = Bind(request.Run, identity);
            var deadline = identity.StartedUtc.AddMinutes(plan.Limits.TaskMinutes[request.Stage]);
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

    private static async Task ExecuteAsync(BatchRequest request, PilotPlan plan, string model, CancellationTokenSource stop)
    {
        var dir = Path.Combine(request.Run, request.Stage);
        Directory.CreateDirectory(dir);
        var done = Path.Combine(dir, "done.json");
        var report = Path.Combine(dir, request.Stage + ".json");
        var previous = request.Stage switch { "pilot" => "smoke", "smoke" => "validate", _ => null };
        if (previous != null)
        {
            var prior = Path.Combine(request.Run, previous);
            Verify(Path.Combine(prior, "done.json"), Path.Combine(prior, previous + ".json"));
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

                    Save(report, new { features = 216, outputs = 5, backend = "TorchSharp CPU", plan.Seeds, plan.Search, plan.Limits });
                }
                else
                {
                    throw new NotSupportedException("Decision capture is pending.");
                }
            }
            finally
            {
                await net.StopAsync(CancellationToken.None);
            }

            stop.Token.ThrowIfCancellationRequested();
            Save(done, Digest(report));
            Console.WriteLine($"Verified {request.Stage}: {report}");
        }
        catch (Exception ex)
        {
            Save(Path.Combine(dir, $"failure-{DateTime.UtcNow.Ticks}.json"), new { request.Stage, ex.Message, utc = DateTimeOffset.UtcNow });
            throw;
        }
    }

    private static void Verify(string marker, string report)
    {
        if (Load<string>(marker) != Digest(report))
        {
            throw new InvalidDataException($"Stale report: {report}");
        }
    }
}
