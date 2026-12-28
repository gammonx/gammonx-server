using System.Text.Json;

using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;
using GammonX.Mars.Training.Validation;

namespace GammonX.Mars.Training.Tests.Validation;

/// <summary>Checks audit selection, replay and sealed shard integrity.</summary>
public sealed class SearchPilotTests
{
    private static readonly SearchPolicyOptions Policy = new(0.02, 5, 0.05, [0.02, 0.10], [2, 3], 0.90, 1e-6, 0.015, 0.05);

    /// <summary>Ensures only full audits affect policy recall.</summary>
    [Fact]
    public void SelectionNeedsFullAuditsAndIncludesConfidentErrors()
    {
        var stats = new SearchPilotStats(Policy);
        var decision = Example();
        stats.Add(decision with { Reason = "topK" });
        Assert.Throws<InvalidDataException>(() => stats.Select());

        stats.Add(decision);
        var selected = stats.Select();
        Assert.NotNull(selected);
        Assert.Equal(0.10, selected.Gap);
        Assert.Equal(3, selected.K);
        Assert.Equal(1, selected.Recall);
        Assert.Equal(3, selected.Boards);
    }

    /// <summary>Requires full search when no policy meets the recall target.</summary>
    [Fact]
    public void FallsBackToFullSearchWhenAllGapsMiss()
    {
        var stats = new SearchPilotStats(Policy);
        stats.Add(Example() with { Gap = 0.2 });
        Assert.Null(stats.Select());
    }

    /// <summary>Verifies round-trip consistency and rejects malformed decisions.</summary>
    [Fact]
    public void ChecksRoundTripAndRejectsCorruptShards()
    {
        var row = Example();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(row, SearchBatchPlan.Json);
        var saved = JsonSerializer.Deserialize<SearchDecision>(bytes, SearchBatchPlan.Json)!;
        SearchCapture.CheckReplay(saved, row);
        Assert.Throws<InvalidDataException>(() => SearchCapture.CheckReplay(saved, row with { Winner = 0 }));
        var reranked = row with { Candidates = [row.Candidates[0] with { HardRank = 2 }, .. row.Candidates[1..]] };
        Assert.Throws<InvalidDataException>(() => SearchCapture.CheckReplay(saved, reranked));
        saved.Candidates[0].Features[2] = float.NaN;
        Assert.Throws<InvalidDataException>(() => SearchDecisionObserver.Check(saved.Candidates[0]));
        Assert.Throws<InvalidDataException>(() => SearchDecisionObserver.Check(saved.Candidates[1] with { Target = [] }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SearchDecision>(bytes.AsSpan(0, 32), SearchBatchPlan.Json));
    }

    /// <summary>Ignores partial shards and rejects damaged sealed payloads.</summary>
    [Fact]
    public void OnlySealedShardsCountAndCorruptPayloadFails()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "games-00000000.jsonl.gz");
            string empty = SearchCapture.ShardIndex(dir.FullName, true);
            File.WriteAllText(path, "partial");
            Assert.Equal(empty, SearchCapture.ShardIndex(dir.FullName, true));
            var shard = new SearchShard(1, 0, 1, 1, 1, BatchFiles.Digest(path), 1, 0);
            BatchFiles.Save(path + ".json", shard);
            Assert.NotEqual(empty, SearchCapture.ShardIndex(dir.FullName, true));
            File.AppendAllText(path, "damaged");
            Assert.Throws<InvalidDataException>(() => SearchCapture.ShardIndex(dir.FullName, true));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static SearchDecision Example()
    {
        SearchCandidate[] candidates = Enumerable.Range(0, 3).Select(i =>
            new SearchCandidate($"id{i}", [], false, new float[216], i + 1, 0, [0.5f, 0, 0, 0, 0],
                3 - i, i * 0.1, [0.5f + 0.05f * i, 0, 0, 0, 0])).ToArray();
        return new SearchDecision(0, 1, "start", true, [1, 2], "contact", 3, 0, 0.06, "audit", 5, candidates, 2);
    }
}
