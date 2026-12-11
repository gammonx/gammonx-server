using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Sidecars;
using GammonX.Mars.Training.Validation;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

internal sealed record DatasetGenerationOptions(
    string OutputPath,
    GameModus Modus,
    int FeatureCount,
    int TotalGames,
    int WorkerCount,
    int SplitSeed,
    bool ExplorationDiagnostics,
    bool SearchDiagnostics)
{
    internal long BufferBytes { get; init; } = DatasetRowSorter.DefaultBufferBytes;
    internal int MergeFanIn { get; init; } = DatasetRowSorter.DefaultFanIn;
    internal bool ReportConstraintMetrics { get; init; }
}

internal static class DatasetGeneration
{
    internal static async Task RunAsync(
        DatasetGenerationOptions options,
        Func<int, CancellationToken, Task<SelfPlayRunResult>> playGame,
        Action<string> report,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.TotalGames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.WorkerCount);

        using var workspace = new DatasetWorkspace(options.OutputPath, report);
        var stagingPath = Path.Combine(workspace.DirectoryPath, "dataset.csv");
        var staged = new DatasetPaths(stagingPath);
        var sorter = new DatasetRowSorter(workspace.DirectoryPath, options.SplitSeed, options.BufferBytes, options.MergeFanIn);
        var labelCount = WellKnownCsvHeaders.LabelCount(options.Modus);
        var stopwatch = Stopwatch.StartNew();
        var nextProgressAt = TimeSpan.Zero;
        var completed = 0;
        var discarded = 0;
        var totalTurnCount = 0L;
        var gamesWithTurnCount = 0;
        var totalPredVariance = 0d;
        var predVarianceCount = 0;
        var constraintMetrics = options.ReportConstraintMetrics ? new ConstraintMetricsAccumulator() : null;

        using var stopProduction = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var channelOptions = new BoundedChannelOptions(Math.Min(options.WorkerCount, 16)) { SingleReader = true };
        var channel = Channel.CreateBounded<GameResultRecord>(channelOptions);
        Exception? productionError;

        using (var games = new StreamWriter(staged.Games, false, Encoding.UTF8))
        using (var exploration = options.ExplorationDiagnostics ? new StreamWriter(staged.Exploration, false, Encoding.UTF8) : null)
        using (var search = options.SearchDiagnostics ? new StreamWriter(staged.Search, false, Encoding.UTF8) : null)
        using (var dataRow = new StringWriter())
        using (var trajectoryRow = new StringWriter())
        {
            games.WriteLine(WellKnownCsvHeaders.GamesSidecarHeader);
            exploration?.WriteLine(WellKnownCsvHeaders.ExplorationSidecarHeader);
            search?.WriteLine(WellKnownCsvHeaders.SelectiveTwoPlySearchSidecarHeader);
            var production = ProduceAsync(options, playGame, channel.Writer, stopProduction.Token);
            try
            {
                await foreach (var game in channel.Reader.ReadAllAsync())
                {
                    var result = game.Result;
                    var trajectory = result?.Trajectory;
                    if (result is not null)
                    {
                        totalTurnCount += result.TurnCount;
                        gamesWithTurnCount++;
                        if (result.ConstraintMetrics is { } metrics)
                        {
                            constraintMetrics?.Merge(metrics);
                        }
                    }

                    if (result is null || trajectory is null || result.Samples.Count == 0 || trajectory.Positions.Count != result.Samples.Count)
                    {
                        discarded++;
                        if (game.Error is not null)
                        {
                            report($"Game {game.Index + 1} failed and was discarded: {game.Error}");
                        }
                    }
                    else
                    {
                        for (var index = 0; index < result.Samples.Count; index++)
                        {
                            var row = new TrainingDataRow(trajectory.GameId, trajectory.Positions[index], result.Samples[index].Label);
                            TrainingCsvWriter.WriteRow(dataRow, row, labelCount, options.FeatureCount);
                            TrajectoryCsvWriter.WritePosition(trajectoryRow, row);
                            sorter.Add(trajectory.GameId, dataRow.ToString(), trajectoryRow.ToString());
                            dataRow.GetStringBuilder().Clear();
                            trajectoryRow.GetStringBuilder().Clear();
                        }

                        TrajectoryCsvWriter.WriteGame(games, trajectory.Metadata);
                        if (exploration is not null && result.ExplorationDecisions is { } explorationDecisions)
                        {
                            ExplorationCsvWriter.WriteDecisions(exploration, explorationDecisions);
                        }

                        if (search is not null && result.SearchDecisions is { } searchDecisions)
                        {
                            SelectiveTwoPlySearchCsvWriter.WriteDecisions(search, searchDecisions);
                        }

                        completed++;
                        if (result.PredictionVariance is { } variance)
                        {
                            totalPredVariance += variance;
                            predVarianceCount++;
                        }
                    }

                    if (stopwatch.Elapsed >= nextProgressAt)
                    {
                        report($"  {completed + discarded,6} / {options.TotalGames} completed={completed} discarded={discarded} samples={sorter.RowCount:N0}");
                        nextProgressAt = stopwatch.Elapsed + TimeSpan.FromSeconds(1);
                    }
                }
            }
            catch
            {
                // A storage failure must release producers blocked on a full channel.
                await stopProduction.CancelAsync();
                await production;
                throw;
            }

            productionError = await production;
        }

        var processed = completed + discarded;
        var incomplete = processed < options.TotalGames || productionError is not null;
        if (incomplete)
        {
            report($"Generation incomplete: {processed} of {options.TotalGames} games processed.");
            if (productionError is not null && productionError is not OperationCanceledException)
            {
                report(productionError.ToString());
            }
        }

        report($"Done. Completed={completed}  Discarded={discarded}  Total samples={sorter.RowCount:N0}");
        if (gamesWithTurnCount > 0)
        {
            report($"Avg turns/game : {(double)totalTurnCount / gamesWithTurnCount:F1}");
        }

        if (predVarianceCount > 0)
        {
            report($"Avg pred variance: {totalPredVariance / predVarianceCount:F5}  (over {predVarianceCount} completed games)");
        }

        if (constraintMetrics?.Complete() is { RowCount: > 0 } constraints)
        {
            report($"Output constraints: rows={constraints.RowCount:N0} invalid={constraints.InvalidRowCount:N0} "
                + $"({constraints.InvalidRate:P2}) rules={constraints.RuleViolationCount:N0} "
                + $"avgSeverity={constraints.AverageSeverity:F5} maxSeverity={constraints.MaxSeverity:F5}");
        }

        if (!incomplete && !sorter.HasBothPartitions)
        {
            report("The stable validation split produced an empty partition. Use more games or a different validation split seed.");
            return;
        }

        if (incomplete && sorter.RowCount == 0)
        {
            return;
        }

        var allToTraining = incomplete && !sorter.HasBothPartitions;
        if (allToTraining)
        {
            report("The stable validation split produced an empty partition. Writing all available samples to partial training output.");
        }

        var outputPath = incomplete ? GetPartialOutputPath(options.OutputPath) : options.OutputPath;
        var output = new DatasetPaths(outputPath);
        var trainingCount = allToTraining ? sorter.RowCount : sorter.TrainingCount;
        var validationCount = allToTraining ? 0L : sorter.ValidationCount;
        report($"Train={trainingCount:N0}  Validation={validationCount:N0}  Seed={options.SplitSeed}");
        report("Writing CSV files...");
        var header = TrainingCsvWriter.GetHeader(labelCount, options.FeatureCount);
        sorter.Write(staged, header, allToTraining);
        workspace.PublishGenerated(staged, output, options.ExplorationDiagnostics, options.SearchDiagnostics);

        report($@"Elapsed: {stopwatch.Elapsed:dd\:hh\:mm\:ss}");
        report(incomplete ? "Partial output complete." : "Complete.");
    }

    private static async Task<Exception?> ProduceAsync(
        DatasetGenerationOptions options,
        Func<int, CancellationToken, Task<SelfPlayRunResult>> playGame,
        ChannelWriter<GameResultRecord> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = options.WorkerCount,
                CancellationToken = cancellationToken
            };

            await Parallel.ForAsync(0, options.TotalGames, parallelOptions, async (index, token) =>
            {
                GameResultRecord game;
                try
                {
                    var result = await playGame(index, token);
                    game = new GameResultRecord(index, result, null);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    game = new GameResultRecord(index, null, exception);
                }

                await writer.WriteAsync(game, token);
            });

            return null;
        }
        catch (Exception exception)
        {
            // The consumer still drains the results already queued on a recoverable stop.
            return exception;
        }
        finally
        {
            writer.Complete();
        }
    }

    private static string GetPartialOutputPath(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(outputPath);
        var extension = Path.GetExtension(outputPath);
        return Path.Combine(directory, $"{fileName}.partial{extension}");
    }

    private readonly record struct GameResultRecord(int Index, SelfPlayRunResult? Result, Exception? Error);
}
