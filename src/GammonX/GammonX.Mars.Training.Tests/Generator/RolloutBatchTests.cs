using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Tests.Generator;

public sealed class RolloutBatchTests
{
    private static readonly RolloutSnapshot Snapshot = new(1, "test", true, false, 30, false,
        new float[216], [0.5f, 0.2f, 0.1f, 0.1f, 0f]);

    [Fact]
    public void SummaryUsesSignedScoresAndSampleStandardError()
    {
        var counts = new RolloutCounts();
        counts.Record(GameResult.Backgammon);
        counts.Record(GameResult.LostSingle);

        var result = RolloutPositionResult.From(Snapshot, counts);

        Assert.Equal(1d, result.RolloutEquity);
        Assert.Equal(2d, result.EquityStandardError);
        Assert.Equal(0.2, result.RawEquity, 5);
        Assert.Equal(1, result.BackgammonWins);
        Assert.Equal(1, result.SingleLosses);
        Assert.True(result.IncludedInTraining);
    }

    [Fact]
    public void TurnLimitExitsAreCountedAndExcludePosition()
    {
        var counts = new RolloutCounts();
        counts.Record(GameResult.Unknown);
        var empty = RolloutPositionResult.From(Snapshot, counts);
        Assert.False(empty.IncludedInTraining);
        Assert.Null(empty.Labels);
        Assert.Null(empty.RolloutEquity);
        Assert.Null(empty.EquityStandardError);

        counts.Record(GameResult.LostGammon);
        var partial = RolloutPositionResult.From(Snapshot, counts);
        Assert.Equal(2, partial.Attempts);
        Assert.Equal(1, partial.Completed);
        Assert.Equal(1, partial.TurnLimitExits);
        Assert.Equal(-2d, partial.RolloutEquity);
        Assert.Null(partial.EquityStandardError);
        Assert.False(partial.IncludedInTraining);
    }

    [Fact]
    public void ReaderChecksFiveExportedLabelsAgainstActualCounts()
    {
        var counts = new RolloutCounts();
        counts.Record(GameResult.Single);
        counts.Record(GameResult.Single);
        counts.Record(GameResult.LostSingle);
        var result = RolloutPositionResult.From(Snapshot, counts);
        var trajectory = new TrajectoryPosition(30, true, Snapshot.Features, Snapshot.RawPrediction);
        var row = new TrainingDataRow(Guid.Empty, trajectory, result.Labels!);
        string path = Path.GetTempFileName();
        try
        {
            TrainingCsvWriter.Write(path, GameModus.Backgammon, [row], 216);
            RolloutBatch.VerifyTrainingCsv(path, [(Snapshot, result)]);

            TrainingCsvWriter.Write(path, GameModus.Backgammon, [row with { Label = [1, 0, 0, 0, 0] }], 216);
            Assert.Throws<InvalidDataException>(() => RolloutBatch.VerifyTrainingCsv(path, [(Snapshot, result)]));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
