using System.Text.Json;
using System.Text.Json.Serialization;

using GammonX.Mars.Training.Generator;

namespace GammonX.Mars.Training.Batch;

/// <summary>Identifies the immutable search teacher.</summary>
/// <param name="Path">Weights path relative to the plan.</param>
/// <param name="Sha256">Weights digest.</param>
/// <param name="MetadataSha256">Appended metadata digest.</param>
/// <param name="Architecture">Expected architecture.</param>
/// <param name="OutputMode">Expected probability semantics.</param>
internal sealed record CheckpointOptions(string Path, string Sha256, string MetadataSha256, string Architecture, string OutputMode);
/// <summary>Separates game dice from audit sampling.</summary>
/// <param name="Pilot">Self-play dice seed.</param>
/// <param name="Sampling">Independent audit seed.</param>
/// <param name="Training">Independent training order seed.</param>
internal sealed record SearchSeeds(int Pilot, int Sampling, int Training = 0);
/// <summary>Specifies the execution environment.</summary>
/// <param name="RemoteConsoleOnly">Require the remote launcher flag.</param>
internal sealed record BatchExecution(bool RemoteConsoleOnly);
/// <summary>Bounds the batch resource usage.</summary>
/// <param name="PilotDecisions">Number of eligible decisions to analyze.</param>
/// <param name="ShardGames">Games per sealed shard.</param>
/// <param name="WorkersMax">Maximum simultaneous games.</param>
/// <param name="StallMinutes">Minutes allowed without progress.</param>
/// <param name="RunHoursMax">Total elapsed run budget in hours.</param>
/// <param name="FreeGiBReserve">Minimum free disk space in GiB.</param>
/// <param name="ShutdownGraceSeconds">Seconds reserved for stopping workers.</param>
/// <param name="TaskMinutes">Wall-clock limit per stage in minutes.</param>
internal sealed record BatchLimits(int PilotDecisions, int ShardGames, int WorkersMax, int StallMinutes, int RunHoursMax,
    int FreeGiBReserve, int ShutdownGraceSeconds, Dictionary<string, int> TaskMinutes);
/// <summary>Defines a repeatable search experiment for a frozen Backgammon checkpoint.</summary>
/// <param name="SchemaVersion">Input schema version.</param>
/// <param name="Experiment">Experiment identifier recorded by the caller.</param>
/// <param name="Game">Variant to evaluate.</param>
/// <param name="Parent">Expected teacher identity.</param>
/// <param name="Execution">Launch constraints.</param>
/// <param name="Limits">Resource and time budgets.</param>
/// <param name="Search">Observation and audit options.</param>
/// <param name="Seeds">Independent random streams.</param>
internal sealed record SearchBatchPlan(int SchemaVersion, string Experiment, string Game, CheckpointOptions Parent, BatchExecution Execution,
    BatchLimits Limits, SearchPolicyOptions Search, SearchSeeds Seeds)
{
    /// <summary>Gets the optional frozen dataset settings.</summary>
    [JsonInclude]
    internal DatasetOptions? Preparation { get; init; }

    /// <summary>Gets the optional training parameters.</summary>
    [JsonInclude]
    internal TrialTraining? Training { get; init; }

    /// <summary>Gets the game count for a predeclared screening match.</summary>
    [JsonInclude]
    internal TrialEvaluation? Evaluation { get; init; }

    /// <summary>Shared JSON contract for plans and batch results.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    /// <summary>Reads a plan and validates its search parameters.</summary>
    /// <param name="path">Plan JSON file.</param>
    /// <returns>The validated plan.</returns>
    internal static SearchBatchPlan Read(string path)
    {
        var plan = JsonSerializer.Deserialize<SearchBatchPlan>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Empty plan.");
        plan.Validate();
        return plan;
    }

    /// <summary>Rejects unsupported model semantics and invalid resource or search settings.</summary>
    internal void Validate()
    {
        if (SchemaVersion != 2 || string.IsNullOrWhiteSpace(Experiment) || Game != "Backgammon" ||
            Parent.Architecture != "B" || Parent.OutputMode != "MonotonicCumulative")
        {
            throw new InvalidDataException("Expected a v2 Backgammon search plan and cumulative architecture B checkpoint.");
        }

        if (Limits.PilotDecisions < 1 || Limits.ShardGames < 1 || Limits.WorkersMax < 1 ||
            Limits.StallMinutes < 1 || Limits.FreeGiBReserve < 1 || Limits.RunHoursMax < 1 ||
            Limits.ShutdownGraceSeconds < 1 || new[] { "validate", "smoke", "pilot" }.Any(stage =>
                !Limits.TaskMinutes.TryGetValue(stage, out int minutes) || minutes <= 0 ||
                minutes * 60L <= Limits.ShutdownGraceSeconds))
        {
            throw new InvalidDataException("Invalid resource or time limits.");
        }

        Preparation?.Validate(this);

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
