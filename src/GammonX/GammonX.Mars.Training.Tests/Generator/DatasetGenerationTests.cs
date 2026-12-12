using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Tests.Generator;

public sealed class DatasetGenerationTests
{
    [Fact]
    public async Task GenerationWritesPairedRowsAndDiagnosticsForEachCompletedGame()
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-generate-");
        try
        {
            var output = new DatasetPaths(Path.Combine(directory.FullName, "dataset.csv"));
            var options = new DatasetGenerationOptions(output.Training, GameModus.Fevga, 1, 3, 2, 17, true, true)
            {
                BufferBytes = 1,
                MergeFanIn = 2
            };
            var first = MakeGame(1);
            var validation = MakeGame(5);
            var discarded = new SelfPlayRunResult([], 10, null);
            var results = new[] { first, validation, discarded };

            await DatasetGeneration.RunAsync(options, (index, _) => Task.FromResult(results[index]), _ => { },
                TestContext.Current.CancellationToken);

            var training = TrajectoryCsvReader.ReadRows(output.Training, output.TrainingTrajectory, 3);
            var heldOut = TrajectoryCsvReader.ReadRows(output.Validation, output.ValidationTrajectory, 3);
            Assert.Equal([1f, 2f], training.Select(row => row.Position.Features[0]));
            Assert.Equal([5f, 6f], heldOut.Select(row => row.Position.Features[0]));
            Assert.All(training, row => Assert.Equal(GameId(1), row.GameId));
            Assert.All(heldOut, row => Assert.Equal(GameId(5), row.GameId));
            Assert.Equal([0.75f, 0.25f, 0f, 0.125f, 0f], training[^1].Label);
            Assert.True(training[^1].Position.IsTerminal);
            Assert.Equal(2, TrajectoryCsvReader.ReadGames(output.Games).Count);
            Assert.Equal(2, ExplorationCsvReader.ReadDecisions(output.Exploration).Count());
            Assert.Equal(2, SelectiveTwoPlySearchCsvReader.ReadDecisions(output.Search).Count());
            Assert.Empty(directory.EnumerateDirectories());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StoppedGenerationWithOnePartitionKeepsArrivalOrderInPartialTraining()
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-generate-partial-");
        try
        {
            var output = new DatasetPaths(Path.Combine(directory.FullName, "dataset.csv"));
            var partial = new DatasetPaths(Path.Combine(directory.FullName, "dataset.partial.csv"));
            var options = new DatasetGenerationOptions(output.Training, GameModus.Fevga, 1, 4, 1, 17, false, false)
            {
                BufferBytes = 1,
                MergeFanIn = 2
            };
            File.WriteAllText(output.Training, "previous output");
            File.WriteAllText(output.Search, "full dataset diagnostics");
            File.WriteAllText(partial.Search, "old partial search");
            File.WriteAllText(partial.Exploration, "old partial exploration");
            var messages = new List<string>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var runningLastGame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var generation = DatasetGeneration.RunAsync(options, PlayGame, messages.Add, stop.Token);

            await runningLastGame.Task.WaitAsync(TimeSpan.FromSeconds(10), stop.Token);
            await stop.CancelAsync();
            await generation.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            var rows = TrajectoryCsvReader.ReadRows(partial.Training, partial.TrainingTrajectory, 3);
            Assert.Equal([GameId(7), GameId(7), GameId(1), GameId(1)], rows.Select(row => row.GameId));
            Assert.Empty(TrajectoryCsvReader.ReadRows(partial.Validation, partial.ValidationTrajectory, 3));
            Assert.Equal(2, TrajectoryCsvReader.ReadGames(partial.Games).Count);
            Assert.Equal("previous output", File.ReadAllText(output.Training));
            Assert.Equal("full dataset diagnostics", File.ReadAllText(output.Search));
            Assert.False(File.Exists(partial.Exploration));
            Assert.False(File.Exists(partial.Search));
            Assert.Contains($"Avg turns/game : {2d:F1}", messages);
            Assert.Empty(directory.EnumerateDirectories());

            async Task<SelfPlayRunResult> PlayGame(int index, CancellationToken cancellationToken)
            {
                if (index == 2)
                {
                    throw new InvalidOperationException("Game failed before returning a turn count.");
                }

                if (index == 3)
                {
                    runningLastGame.SetResult();
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return MakeGame(index == 0 ? 7 : 1);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FailedPublicationRestoresDisabledDiagnostics()
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-generate-rollback-");
        try
        {
            var output = new DatasetPaths(Path.Combine(directory.FullName, "dataset.csv"));
            var options = new DatasetGenerationOptions(output.Training, GameModus.Fevga, 1, 2, 1, 17, false, true);
            File.WriteAllText(output.Training, "previous training");
            File.WriteAllText(output.Exploration, "previous exploration");
            Directory.CreateDirectory(output.Search);

            await Assert.ThrowsAnyAsync<IOException>(() => DatasetGeneration.RunAsync(options,
                (index, _) => Task.FromResult(MakeGame(index == 0 ? 1 : 5)), _ => { }, TestContext.Current.CancellationToken));

            Assert.Equal("previous training", File.ReadAllText(output.Training));
            Assert.Equal("previous exploration", File.ReadAllText(output.Exploration));
            Assert.False(File.Exists(output.Games));
            Assert.Empty(directory.EnumerateDirectories(".mars-dataset-*"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriterFailureReleasesWorkerBlockedByBackpressure()
    {
        var directory = Directory.CreateTempSubdirectory("gammonx-generate-failure-");
        try
        {
            var output = new DatasetPaths(Path.Combine(directory.FullName, "dataset.csv"));
            var options = new DatasetGenerationOptions(output.Training, GameModus.Fevga, 1, 20, 1, 17, false, false);
            File.WriteAllText(output.Training, "previous output");
            var started = 0;
            using var releaseWriter = new ManualResetEventSlim();
            var queueFull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancellationToken = TestContext.Current.CancellationToken;

            var generation = Task.Run(() => DatasetGeneration.RunAsync(options, PlayGame, Report, cancellationToken), cancellationToken);
            try
            {
                await queueFull.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                Assert.Equal(3, Volatile.Read(ref started));
            }
            finally
            {
                releaseWriter.Set();
            }

            await Assert.ThrowsAsync<InvalidDataException>(
                () => generation.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
            Assert.True(Volatile.Read(ref started) < options.TotalGames);
            Assert.Equal("previous output", File.ReadAllText(output.Training));
            Assert.Empty(directory.EnumerateDirectories());

            Task<SelfPlayRunResult> PlayGame(int index, CancellationToken _)
            {
                Interlocked.Increment(ref started);
                if (index == 2)
                {
                    queueFull.SetResult();
                }

                var result = MakeGame(index + 1);
                return Task.FromResult(index == 1 ? result with { Samples = [(result.Samples[0].Features, []), result.Samples[1]] } : result);
            }

            void Report(string message)
            {
                if (message.Contains("completed=1", StringComparison.Ordinal) && !releaseWriter.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The test did not release the dataset writer.");
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static SelfPlayRunResult MakeGame(int number)
    {
        var gameId = GameId(number);
        var first = new TrajectoryPosition(0, false, [number], [0.5f, 0, 0, 0, 0]);
        var last = new TrajectoryPosition(1, true, [number + 1], [0.75f, 0, 0, 0, 0], true);
        var trajectory = new GameTrajectory(gameId, [first, last], GameResult.Single, GameResult.LostSingle, true);
        var exploration = new ExplorationDecision(gameId, GameModus.Fevga, 1, true, false, 1, 0.5, null, null, ExplorationChoice.Greedy, 1, 0.5);
        var search = new SelectiveTwoPlySearchDecision(
            gameId, GameModus.Fevga, 1, false, 1, 0, 0, 0.5, null, null, default, null, null, null, null, null);
        return new SelfPlayRunResult(
            [(first.Features, [0.5f, 0, 0, 0, 0]), (last.Features, [0.75f, 0.25f, 0, 0.125f, 0])],
            2, null, trajectory, [exploration], SearchDecisions: [search]);
    }

    private static Guid GameId(int number)
    {
        return new Guid(number, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }
}
