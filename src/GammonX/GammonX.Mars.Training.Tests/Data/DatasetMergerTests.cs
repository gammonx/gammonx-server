using GammonX.Mars.Training.Data;

namespace GammonX.Mars.Training.Tests.Data;

public sealed class DatasetMergerTests
{
    [Fact]
    public void MergePreservesSeededOrderAndPairedRowsAcrossRuns()
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-merge-");
        try
        {
            var first = new DatasetPaths(Path.Combine(directory.FullName, "first.csv"));
            var other = new DatasetPaths(Path.Combine(directory.FullName, "other.csv"));
            WriteInput(first.Training, (7, 0, "70"), (5, 0, "50"), (1, 0, "1.00"));
            WriteInput(first.Validation, (11, 0, "110"), (7, 1, "71"));
            WriteInput(other.Training, (1, 1, "1.10"), (5, 1, "51"));
            WriteGames(first.Games, (7, "2"), (5, "2"), (1, "2"), (11, "1"));
            WriteGames(other.Games, (1, "3"), (5, "3"));

            // A one-byte budget spills every row. The fan-in forces two merge passes before final output.
            var inputs = new[] { first.Training, first.Validation, other.Training };
            DatasetMerger.Merge(inputs, first.Training, 3, 1, 17, _ => { }, bufferBytes: 1, fanIn: 2);

            Assert.Equal(["1.00", "1.10", "70", "71", "110"], ReadFeatures(first.Training));
            Assert.Equal([TrajectoryRow(1, 0), TrajectoryRow(1, 1), TrajectoryRow(7, 0), TrajectoryRow(7, 1), TrajectoryRow(11, 0)],
                File.ReadLines(first.TrainingTrajectory).Skip(1));
            Assert.Equal(["50", "51"], ReadFeatures(first.Validation));
            Assert.Equal([TrajectoryRow(5, 0), TrajectoryRow(5, 1)], File.ReadLines(first.ValidationTrajectory).Skip(1));
            Assert.Equal([GameRow(7, "2"), GameRow(5, "2"), GameRow(1, "2"), GameRow(11, "1")], File.ReadLines(first.Games).Skip(1));
            Assert.Empty(directory.EnumerateDirectories());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InPlaceMergeRequiresBothExistingPartitions(bool useValidationInput)
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-merge-in-place-");
        try
        {
            var output = new DatasetPaths(Path.Combine(directory.FullName, "data.csv"));
            WriteInput(output.Training, (1, 0, "10"), (5, 0, "50"));
            WriteInput(output.Validation, (7, 0, "70"), (5, 1, "51"));
            WriteGames(output.Games, (1, "1"), (5, "2"), (7, "1"));
            var input = useValidationInput ? output.Validation : output.Training;
            var omitted = useValidationInput ? output.Training : output.Validation;
            string[] files = [output.Training, output.Validation, output.TrainingTrajectory, output.ValidationTrajectory, output.Games];
            var previous = files.Select(File.ReadAllText).ToArray();

            var error = Assert.Throws<IOException>(() => DatasetMerger.Merge([input], output.Training, 3, 1, 17, _ => { }));

            Assert.Contains(omitted, error.Message);
            Assert.Equal(previous, files.Select(File.ReadAllText));
            Assert.Empty(directory.EnumerateDirectories());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergeFailurePreservesExistingOutputs(bool failDuringPublication)
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-merge-failure-");
        try
        {
            var input = new DatasetPaths(Path.Combine(directory.FullName, "input.csv"));
            var output = new DatasetPaths(Path.Combine(directory.FullName, "output.csv"));
            WriteInput(input.Training, (1, 0, "10"), (5, 0, "50"));
            WriteGames(input.Games, (1, "1"), (5, "1"));
            File.WriteAllText(output.Training, "previous training");
            File.WriteAllText(output.TrainingTrajectory, "previous trajectory");
            File.WriteAllText(output.Games, "previous metadata");
            if (failDuringPublication)
            {
                Directory.CreateDirectory(output.ValidationTrajectory);
            }
            else
            {
                File.AppendAllLines(input.TrainingTrajectory, [TrajectoryRow(5, 1)]);
            }

            var error = Record.Exception(() => DatasetMerger.Merge([input.Training], output.Training, 3, 1, 17, _ => { }));

            if (failDuringPublication)
            {
                Assert.IsAssignableFrom<IOException>(error);
            }
            else
            {
                Assert.IsType<InvalidDataException>(error);
            }

            Assert.Equal("previous training", File.ReadAllText(output.Training));
            Assert.Equal("previous trajectory", File.ReadAllText(output.TrainingTrajectory));
            Assert.Equal("previous metadata", File.ReadAllText(output.Games));
            Assert.False(File.Exists(output.Validation));
            Assert.Empty(directory.EnumerateDirectories(".mars-dataset-*"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IEnumerable<string> ReadFeatures(string path)
    {
        return File.ReadLines(path).Skip(1).Select(line => line.Split(',')[0]);
    }

    private static void WriteInput(string path, params (int Game, int Turn, string Feature)[] rows)
    {
        File.WriteAllLines(path, ["f0," + WellKnownCsvHeaders.TrainingDataHeaderGammon, .. rows.Select(row => $"{row.Feature},0.5,0,0")]);
        var trajectory = Path.ChangeExtension(path, ".trajectory.csv");
        File.WriteAllLines(trajectory, [WellKnownCsvHeaders.TrajectorySidecarHeader, .. rows.Select(row => TrajectoryRow(row.Game, row.Turn))]);
    }

    private static void WriteGames(string path, params (int Game, string Turns)[] games)
    {
        File.WriteAllLines(path, [WellKnownCsvHeaders.GamesSidecarHeader, .. games.Select(game => GameRow(game.Game, game.Turns))]);
    }

    private static string TrajectoryRow(int game, int turn)
    {
        return $"{GameId(game):D},{turn},1,0,0.5,0,0,0,0";
    }

    private static string GameRow(int game, string turns)
    {
        return $"{GameId(game):D},{turns},1,Single,Single";
    }

    private static Guid GameId(int value)
    {
        return new Guid(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }
}
