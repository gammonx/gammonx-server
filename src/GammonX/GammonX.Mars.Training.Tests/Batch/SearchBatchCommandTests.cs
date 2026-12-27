using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Data;

namespace GammonX.Mars.Training.Tests.Batch;

/// <summary>Checks batch argument parsing and run isolation.</summary>
public sealed class SearchBatchCommandTests
{
    /// <summary>Rejects malformed requests before creating files.</summary>
    [Fact]
    public void RequiresExplicitKnownStage()
    {
        string[] args = ["search", "--plan", "plan.json", "--run", "run", "--stage", "validate"];
        Assert.Equal("validate", SearchBatchRequest.Parse(args).Stage);
        Assert.Throws<ArgumentException>(() => SearchBatchRequest.Parse(args[..^1]));
        args[^1] = "unknown";
        Assert.Throws<ArgumentException>(() => SearchBatchRequest.Parse(args));
    }

    /// <summary>Prevents accidental mixing of inputs or executable versions.</summary>
    [Fact]
    public void ResumeRetainsStartAndRejectsChangedInputs()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var first = new SearchRunManifest("plan", "model", "meta", "binary", "rev", "host", DateTimeOffset.UtcNow);
            var later = first with { StartedUtc = first.StartedUtc.AddHours(1) };
            BatchFiles.Bind(directory.FullName, first);
            Assert.Equal(first, BatchFiles.Bind(directory.FullName, later));
            Assert.Throws<InvalidDataException>(() => BatchFiles.Bind(directory.FullName, later with { PlanHash = "other" }));
            Assert.Throws<InvalidDataException>(() => BatchFiles.Bind(directory.FullName, later with { BinaryHash = "other" }));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
