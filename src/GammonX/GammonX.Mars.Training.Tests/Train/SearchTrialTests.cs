using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Train;

namespace GammonX.Mars.Training.Tests.Train;

/// <summary>Checks repeatable ordering, input boundaries and parent retention.</summary>
public sealed class SearchTrialTests
{
    /// <summary>Restores each epoch without replaying the random draws of its predecessors.</summary>
    [Fact]
    public void PairOrderIsDeterministicAndComplete()
    {
        var order = NetTrainer.PairOrder(80, 57, 2);

        Assert.Equal(order, NetTrainer.PairOrder(80, 57, 2));
        Assert.NotEqual(order, NetTrainer.PairOrder(80, 57, 3));
        Assert.Equal(Enumerable.Range(0, 80), order.Order());
        Assert.All(order.Chunk(2), pair => Assert.Equal(pair[0] + 1, pair[1]));
        Assert.Throws<InvalidDataException>(() => NetTrainer.PairOrder(79, 57, 2));
    }

    /// <summary>Rejects arbitrary paths and accepts a controlled stop for a named dataset.</summary>
    [Fact]
    public void TrialArgumentsBindOneRecipe()
    {
        string[] args = ["--recipe", "mixed", "--name", "check", "--import-run", "prior", "--exercise", "--pause-after", "1"];

        var request = TrialRequest.Parse(args);

        Assert.Equal(Path.GetFullPath("prior"), request.ImportRun);
        Assert.True(request.Exercise);
        Assert.Equal(1, request.PauseAfter);
        args[3] = "../other";
        Assert.Throws<ArgumentException>(() => TrialRequest.Parse(args));
    }

    /// <summary>Skips unchanged students even if their metadata differs.</summary>
    [Fact]
    public void ParentCannotChallengeItself()
    {
        Assert.False(SearchTrial.IsChallenger(0, "copy", "parent"));
        Assert.False(SearchTrial.IsChallenger(1, "parent", "parent"));
        Assert.True(SearchTrial.IsChallenger(1, "new", "parent"));
    }
}
