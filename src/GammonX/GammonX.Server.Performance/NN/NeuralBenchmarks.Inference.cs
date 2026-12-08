using GammonX.Mars.NN;
using GammonX.Engine.Services;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using Newtonsoft.Json;
using System.Diagnostics;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{

    public async Task MeasureSharedWorkerInference()
    {
        var maxBatchSize = ReadTuningInt("GAMMONX_PERF_BATCH_SIZE", BatchedNeuralEvalService.DefaultMaxBatchSize);
        using var neural = backend.CreateService(GameModus.Backgammon, maxBatchSize);
        await neural.StartAsync(cancellationToken);
        output.WriteLine(backend.Describe());

        try
        {
            var service = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(FeatureEvalServiceFactory.Create(GameModus.Backgammon, neural));
            var contract = JsonConvert.DeserializeObject<BoardModelContract>(MockBoards.PerformanceBoard1);
            Assert.NotNull(contract);

            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(contract);
            var features = service.EvalPositionForTraining(new FeatureEvalOptions
            {
                BoardContract = contract,
                IsWhite = false,
                TurnNumber = 0,
            });
            var expected = await neural.PredictAsync(features, board, false, cancellationToken);
            await service.EvalMoveSequencesAsync(new FeatureEvalOptions
            {
                EvalMoveRequest = Request(),
                ContactWeights = EvalWeights.DefaultContactWeights,
                TurnNumber = 0,
            }, cancellationToken);
            // a Hard bot move is a one-ply request of one row per candidate, competing with the Expert searches
            var expectedHardMove = await EvalHardAsync();

            WriteProcessMemory("AfterWarmup");
            var singleLatencies = new List<double>();
            var hardLatencies = new List<double>();
            using var process = Process.GetCurrentProcess();
            var cpuStart = process.TotalProcessorTime;
            var start = Stopwatch.GetTimestamp();

            var first = service.EvalMoveSequencesAsync(new FeatureEvalOptions
            {
                EvalMoveRequest = Request(),
                ContactWeights = EvalWeights.DefaultContactWeights,
                TurnNumber = 0,
            }, cancellationToken);
            var second = service.EvalMoveSequencesAsync(new FeatureEvalOptions
            {
                EvalMoveRequest = Request(),
                ContactWeights = EvalWeights.DefaultContactWeights,
                TurnNumber = 0,
            }, cancellationToken);

            for (var index = 0; index < 100; index++)
            {
                if (first.IsCompleted && second.IsCompleted)
                    break;

                var singleStart = Stopwatch.GetTimestamp();
                var actual = await neural.PredictAsync(features, board, false, cancellationToken);
                singleLatencies.Add(Stopwatch.GetElapsedTime(singleStart).TotalMilliseconds);

                for (var head = 0; head < expected.Length; head++)
                {
                    Assert.InRange(Math.Abs(actual[head] - expected[head]), 0f, 1e-5f);
                }

                var hardStart = Stopwatch.GetTimestamp();
                var hardMove = await EvalHardAsync();
                hardLatencies.Add(Stopwatch.GetElapsedTime(hardStart).TotalMilliseconds);
                Assert.True(expectedHardMove.Equals(hardMove));

                await Task.Delay(TimeSpan.FromMilliseconds(5), cancellationToken);
            }

            var moves = await Task.WhenAll(first, second);
            var wall = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
            WriteProcessMemory("AfterMeasurements");
            Assert.True(moves[0].Equals(moves[1]));
            Assert.NotEmpty(moves[0].Moves);
            Assert.NotEmpty(singleLatencies);

            var ordered = singleLatencies.Order().ToArray();
            var orderedHard = hardLatencies.Order().ToArray();
            output.WriteLine($"MixedMaxBatchSize={maxBatchSize}; MaxRequestBatchSize={BaseFeatureEvalServiceImpl.MaxRequestBatchSize}");
            output.WriteLine("MIXED columns: evaluations,single_predictions,wall_ms,cpu_ms,single_median_ms,single_p95_ms,single_max_ms,hard_evaluations,hard_median_ms,hard_p95_ms,hard_max_ms");
            output.WriteLine(FormattableString.Invariant(
                $"MIXED,2,{ordered.Length},{wall:F6},{cpu:F6},{Median(ordered):F6},{Percentile95(ordered):F6},{ordered[^1]:F6},{orderedHard.Length},{Median(orderedHard):F6},{Percentile95(orderedHard):F6},{orderedHard[^1]:F6}"));

            foreach (var latency in singleLatencies)
            {
                output.WriteLine(FormattableString.Invariant($"MIXED_SINGLE,{latency:F6}"));
            }

            foreach (var latency in hardLatencies)
            {
                output.WriteLine(FormattableString.Invariant($"MIXED_HARD,{latency:F6}"));
            }

            static double Median(double[] sorted) => (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;

            static double Percentile95(double[] sorted) => sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];

            Task<GammonX.Engine.Models.MoveSequenceModel> EvalHardAsync()
            {
                var request = Request();
                request.BotLevel = BotLevel.Hard;
                return service.EvalMoveSequencesAsync(new FeatureEvalOptions
                {
                    EvalMoveRequest = request,
                    ContactWeights = EvalWeights.DefaultContactWeights,
                    TurnNumber = 0,
                }, cancellationToken);
            }

            EvalMoveRequestContract Request()
            {
                var position = JsonConvert.DeserializeObject<BoardModelContract>(MockBoards.PerformanceBoard1);
                Assert.NotNull(position);
                return new EvalMoveRequestContract
                {
                    TurnNumber = 0,
                    Board = position,
                    BotLevel = BotLevel.Expert,
                    IsWhite = false,
                    Modus = GameModus.Backgammon,
                    Rolls = [2, 2, 2, 2]
                };
            }
        }
        finally
        {
            await neural.StopAsync(CancellationToken.None);
            WriteProcessMemory("AfterWorkerStop");
        }
    }
}
