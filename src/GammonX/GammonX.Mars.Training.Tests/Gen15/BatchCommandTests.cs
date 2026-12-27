using GammonX.Mars.Training.Gen15;

namespace GammonX.Mars.Training.Tests.Gen15;

public sealed class BatchCommandTests
{
    [Fact]
    public void RequiresExplicitKnownStage()
    {
        string[] args = ["gen15", "--plan", "plan.json", "--run", "run", "--stage", "validate"];
        Assert.Equal("validate", BatchRequest.Parse(args).Stage);
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse(args[..^1]));
        args[^1] = "unknown";
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse(args));
    }

    [Fact]
    public void ResumeRetainsStartAndRejectsChangedInputs()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var first = new RunManifest("plan", "model", "meta", "binary", "rev", "host", DateTimeOffset.UtcNow);
            var later = first with { StartedUtc = first.StartedUtc.AddHours(1) };
            BatchCommand.Bind(directory.FullName, first);
            Assert.Equal(first, BatchCommand.Bind(directory.FullName, later));
            Assert.Throws<InvalidDataException>(() => BatchCommand.Bind(directory.FullName, later with { PlanHash = "other" }));
            Assert.Throws<InvalidDataException>(() => BatchCommand.Bind(directory.FullName, later with { BinaryHash = "other" }));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
