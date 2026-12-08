using System.Diagnostics;

using GammonX.Engine.Models;

using GammonX.Mars.NN;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private const int SweepRowCount = 4096;
    private const int SweepReferenceRows = 256;
    private static readonly int[] SweepBatchSizes = [1, 8, 16, 32, 48, 64, 96, 128, 192, 256];

    /// <summary>
    /// Measures the cost of one forward pass per batch size on real 2-ply feature rows.
    /// </summary>
    /// <remarks>
    /// The rows go through <see cref="BatchedNeuralEvalService"/>, the production path including the input copy
    /// and the output conversion, but without the search. Each size runs twice, in ascending and in descending order.
    /// </remarks>
    public async Task MeasureForwardSweep()
    {
        var maxBatchSize = SweepBatchSizes[^1];
        using var neural = backend.CreateService(GameModus.Backgammon, maxBatchSize);
        await neural.StartAsync(cancellationToken);
        output.WriteLine(backend.Describe());
        WriteEnvironment([2, 2, 2, 2]);

        try
        {
            var rows = await CaptureSearchRowsAsync(neural);
            output.WriteLine($"SweepRows={rows.Length}; Source=Board1 2-ply rows; MinimumMeasuredMs=2000");

            // every batch size must reproduce the single-row outputs of the same rows
            var reference = new float[SweepReferenceRows][];
            for (var row = 0; row < reference.Length; row++)
            {
                reference[row] = (await neural.PredictBatchAsync([rows[row]], cancellationToken))[0];
            }

            output.WriteLine("FORWARD_SWEEP columns: round,batch_size,passes,rows,wall_ms,cpu_ms,us_per_pass,us_per_row,allocated_bytes_per_pass,max_reference_difference");
            var sizes = ReadSweepSizes();
            int[][] rounds = [sizes, sizes.Reverse().ToArray()];
            for (var round = 0; round < rounds.Length; round++)
            {
                foreach (var batchSize in rounds[round])
                {
                    await MeasureBatchSizeAsync(neural, rows, reference, round + 1, batchSize);
                }
            }

            WriteProcessMemory("AfterSweep");
        }
        finally
        {
            await neural.StopAsync(CancellationToken.None);
        }
    }

    private async Task MeasureBatchSizeAsync(BatchedNeuralEvalService neural, float[][] rows, float[][] reference, int round, int batchSize)
    {
        var batches = Enumerable.Range(0, rows.Length / batchSize)
            .Select(index => rows.Skip(index * batchSize).Take(batchSize).ToArray())
            .ToArray();

        // the first batches cover the reference rows, so they validate the outputs and warm up the size
        var maxDifference = 0f;
        for (var index = 0; index * batchSize < SweepReferenceRows; index++)
        {
            var predictions = await neural.PredictBatchAsync(batches[index], cancellationToken);
            for (var row = 0; row < predictions.Length && index * batchSize + row < SweepReferenceRows; row++)
            {
                var referenceRow = reference[index * batchSize + row];
                for (var head = 0; head < referenceRow.Length; head++)
                {
                    maxDifference = Math.Max(maxDifference, Math.Abs(referenceRow[head] - predictions[row][head]));
                }
            }
        }

        Assert.InRange(maxDifference, 0f, 1e-5f);

        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var started = Stopwatch.GetTimestamp();
        var passes = 0;
        do
        {
            await neural.PredictBatchAsync(batches[passes % batches.Length], cancellationToken);
            passes++;
        }
        while (passes < 50 || Stopwatch.GetElapsedTime(started).TotalMilliseconds < 2000);

        var wallMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        process.Refresh();
        var cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        var measuredRows = (long)passes * batchSize;
        output.WriteLine(FormattableString.Invariant(
            $"FORWARD_SWEEP,{round},{batchSize},{passes},{measuredRows},{wallMs:F3},{cpuMs:F3},{wallMs * 1000 / passes:F3},{wallMs * 1000 / measuredRows:F3},{allocated / passes},{maxDifference:G3}"));
    }

    private static int[] ReadSweepSizes()
    {
        // GAMMONX_PERF_SWEEP_SIZES limits the sweep to a comma-separated subset, for example to probe cores quickly
        var text = Environment.GetEnvironmentVariable("GAMMONX_PERF_SWEEP_SIZES");
        if (text == null)
        {
            return SweepBatchSizes;
        }

        var sizes = text.Split(',').Select(value => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.All(sizes, size => Assert.Contains(size, SweepBatchSizes));
        return sizes;
    }

    private async Task<float[][]> CaptureSearchRowsAsync(BatchedNeuralEvalService neural)
    {
        var contract = JsonConvert.DeserializeObject<BoardModelContract>(MockBoards.PerformanceBoard1);
        Assert.NotNull(contract);

        var capture = new RowCapture(neural, SweepRowCount);
        var service = FeatureEvalServiceFactory.Create(GameModus.Backgammon, capture);
        await service.EvalMoveSequencesAsync(new FeatureEvalOptions
        {
            EvalMoveRequest = new EvalMoveRequestContract
            {
                TurnNumber = 0,
                Board = contract,
                BotLevel = BotLevel.Expert,
                IsWhite = false,
                Modus = GameModus.Backgammon,
                Rolls = [2, 2, 2, 2]
            },
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = 0,
        }, cancellationToken);

        Assert.Equal(SweepRowCount, capture.Rows.Count);
        return capture.Rows.ToArray();
    }

    /// <summary>
    /// Copies the first search rows, because the search reuses its feature buffers after each batch.
    /// </summary>
    private sealed class RowCapture(BatchedNeuralEvalService inner, int limit) : INeuralEvalService
    {
        public List<float[]> Rows { get; } = new(limit);

        public int MaxBatchSize => inner.MaxBatchSize;

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite) =>
            inner.ExtractFeatures(model, board, isWhite);

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination) =>
            inner.ExtractFeatures(model, board, isWhite, destination);

        public Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            foreach (var row in features)
            {
                if (Rows.Count < limit)
                {
                    Rows.Add(row.ToArray());
                }
            }

            return inner.PredictBatchAsync(features, cancellationToken);
        }

        public Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken) =>
            inner.PredictAsync(model, board, isWhite, cancellationToken);
    }
}
