namespace GammonX.Mars.Training.Batch;

/// <summary>Controls independent dataset streams and their sampling budgets.</summary>
/// <param name="Seeds">Independent seeds for validation, benchmark, training, random and replay games.</param>
/// <param name="Validation">Validation decisions after exclusions.</param>
/// <param name="Benchmark">Full-search benchmark decisions after exclusions.</param>
/// <param name="Train">Selective training decision budget.</param>
/// <param name="ExtraRandom">Additional full-search decision budget.</param>
/// <param name="Replay">Replay turn budget.</param>
/// <param name="Maximum">Combined training decision limit.</param>
/// <param name="Goal">Desired rows per recipe.</param>
/// <param name="Minimum">Minimum publishable rows per recipe.</param>
/// <param name="Lambda">Forward-view replay trace decay.</param>
/// <param name="ShardGames">Complete games per preparation shard.</param>
internal sealed record DatasetOptions(Dictionary<string, int> Seeds, int Validation, int Benchmark, int Train,
    int ExtraRandom, int Replay, int Maximum, int Goal, int Minimum, float Lambda, int ShardGames)
{
    /// <summary>Rejects seed collisions and workloads outside the configured limits.</summary>
    /// <param name="plan">Parent plan including pilot streams.</param>
    internal void Validate(SearchBatchPlan plan)
    {
        string[] names = ["validation", "benchmark", "train", "random", "replay"];
        var streams = Seeds.Values.Append(plan.Seeds.Pilot).Append(~plan.Seeds.Pilot).Append(plan.Seeds.Sampling);
        if (names.Any(n => !Seeds.ContainsKey(n)) || streams.Distinct().Count() != Seeds.Count + 3 ||
            Validation <= 0 || Benchmark <= 0 || Train <= 0 || ExtraRandom < 0 || Replay <= 0 ||
            ShardGames <= 0 || Lambda is < 0 or > 1 || Minimum < 40 || Goal < Minimum ||
            (long)Train + ExtraRandom + Replay + 750L * ShardGames > Maximum ||
            !plan.Limits.TaskMinutes.TryGetValue("prepare", out int minutes) || minutes * 60L <= plan.Limits.ShutdownGraceSeconds)
        {
            throw new InvalidDataException("Invalid dataset budgets or overlapping streams.");
        }
    }
}
