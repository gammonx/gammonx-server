using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;
using GammonX.Mars.Training.Validation;

namespace GammonX.Mars.Training.Tests.Data;

/// <summary>Tests split exclusions, quota arithmetic and legacy CSV compatibility.</summary>
public sealed class SearchDatasetTests
{
    /// <summary>Rejects both siblings when the second board overlaps a held-out candidate.</summary>
    [Fact]
    public void PairExclusionIsAtomic()
    {
        var pools = Pools();
        var d = Decision();
        Assert.True(pools.Holdout("validation", d with { Reason = "audit" }));
        Assert.False(pools.Holdout("benchmark", d with { Reason = "audit" }));

        var changed = d with { Before = "other", Candidates = [d.Candidates[0] with { Id = "new" }, d.Candidates[1]] };
        pools.Train("train", changed);
        Assert.Empty(pools.Rows["hard"]);

        pools.Train("train", changed with { Candidates = [changed.Candidates[0], changed.Candidates[1] with { Id = "free" }] });
        Assert.Equal(["A", "B"], pools.Rows["hard"].Select(r => r.Role));
        Assert.Equal(0, pools.CommonSize(2000));
    }

    /// <summary>Applies the limiting source and pair-preserving rounding.</summary>
    [Fact]
    public void QuotasRespectEveryPool()
    {
        var pools = Pools();
        pools.Train("train", Decision());
        var row = pools.Rows["hard"][0];
        foreach (var source in new[] { "random", "hard", "replay" })
        {
            pools.Rows[source].AddRange(Enumerable.Repeat(row, 200));
        }

        pools.Rows["agreement"].AddRange(Enumerable.Repeat(row, 13));
        Assert.Equal(80, pools.CommonSize(200));
        Assert.Equal(40, pools.CommonSize(79));
    }

    /// <summary>Verifies deterministic exports via the actual binary converter and blocks path escapes.</summary>
    [Fact]
    public void ExportsRepeatAndRequireLocalArtifacts()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var pools = Pools();
            pools.Train("train", Decision());
            string first = Path.Combine(dir.FullName, "a.csv");
            string second = Path.Combine(dir.FullName, "b.csv");
            var token = TestContext.Current.CancellationToken;

            SearchExport.Write(first, pools.Rows["hard"], token);
            SearchExport.Write(second, pools.Rows["hard"], token);

            Assert.Equal(BatchFiles.Digest(first), BatchFiles.Digest(second));
            Assert.Equal(BatchFiles.Digest(first + ".jsonl"), BatchFiles.Digest(second + ".jsonl"));
            Assert.Throws<InvalidDataException>(() => DatasetManifest.Resolve(dir.FullName, "../escape"));
            Assert.Throws<FileNotFoundException>(() => DatasetManifest.Resolve(dir.FullName, "missing.gz"));
            Assert.Equal(first, DatasetManifest.Resolve(dir.FullName, "a.csv"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    /// <summary>Scores the chosen candidate against every frozen alternative including teacher ties.</summary>
    [Fact]
    public void BenchmarkUsesAllAlternatives()
    {
        var rows = Decision().Candidates;
        Assert.Equal(0.1, SearchBenchmark.Regret(rows, [1, 0], 1e-6), 6);
        Assert.Equal(0, SearchBenchmark.Regret(rows, [0, 1], 1e-6));
        rows[0] = rows[0] with { Expert = 0.0999999 };
        Assert.Equal(0, SearchBenchmark.Regret(rows, [1, 0], 1e-6));
        Assert.Throws<InvalidDataException>(() => SearchBenchmark.Regret(rows, [1], 1e-6));
    }

    private static SearchPools Pools()
    {
        var policy = new SearchPolicyOptions(.1, 5, .05, [.1], [5], .9, 1e-6, .015, .05);
        return new SearchPools(policy, 27);
    }

    private static SearchDecision Decision()
    {
        var a = new SearchCandidate("A", [], false, new float[216], 1, 0, [.5f, 0, 0, 0, 0], 2, 0, [.5f, 0, 0, 0, 0]);
        var b = a with { Id = "B", HardRank = 2, ExpertRank = 1, Expert = .1, Target = [.55f, 0, 0, 0, 0] };
        return new SearchDecision(0, 1, "initial", true, [1, 2], "contact", 2, 0, 0, "topK", 0, [a, b], 1);
    }
}
