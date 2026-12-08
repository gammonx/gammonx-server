using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Stubs;

using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.NN.Tests.Services;

[Collection(nameof(PerformanceTestCollection))]
public partial class BatchedNeuralEvalServiceTests
{
    [Theory]
    [InlineData(216)]
    [InlineData(266)]
    public async Task AlternatingFullAndPartialBatchesUseOnlyCurrentRows(int featureCount)
    {
        // Arrange
        var backend = FakeNetInferenceBackend.WithOutputs(5, featureCount, (input, rowCount) =>
        {
            Assert.Equal(rowCount * featureCount, input.Length);
            return Enumerable.Range(0, rowCount).SelectMany(row => input.Skip(row * featureCount).Take(5)).ToArray();
        });
        using var service = new BatchedNeuralEvalService(backend, CreateExtractor(featureCount), 4);
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var marker = 0;
            foreach (var count in new[] { 4, 1, 3, 2, 4, 1 })
            {
                var rows = Enumerable.Range(0, count).Select(_ =>
                {
                    var value = ++marker * 100;
                    return Enumerable.Range(0, featureCount).Select(column => (float)(value + column)).ToArray();
                }).ToArray();

                // Act
                var results = await service.PredictBatchAsync(rows, TestContext.Current.CancellationToken);

                // Assert
                Assert.Equal(count, results.Length);
                for (var index = 0; index < count; index++)
                    Assert.Equal(rows[index].Take(5), results[index]);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task MapsMixedSinglesAndGroupsWithoutSplittingOrReorderingRows(int width)
    {
        var seen = new List<int>();
        using var service = CreateService(markers =>
        {
            seen.Add(markers.Length);
            return markers.SelectMany(marker => Enumerable.Range(0, width).Select(column => marker + column)).ToArray();
        }, width);

        await service.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            INeuralEvalService batch = service;
            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();

            var tasks = Enumerable.Range(0, 20).Select(async index =>
            {
                var marker = index * 10;
                if (index % 2 == 0)
                {
                    var result = await service.PredictAsync(new NormalizedEvalResultModel { BlotCount = marker }, board, true, TestContext.Current.CancellationToken);
                    AssertRow(result, marker, width);
                }
                else
                {
                    var result = await batch.PredictBatchAsync([[marker], [marker + 1], [marker + 2]], TestContext.Current.CancellationToken);
                    Assert.Equal(3, result.Length);
                    for (var row = 0; row < result.Length; row++)
                    {
                        AssertRow(result[row], marker + row, width);
                    }
                }
            });
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.All(seen, count => Assert.InRange(count, 1, 4));
            Assert.Equal(40, seen.Sum());
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task RejectsInvalidGroupsBeforeQueueing()
    {
        using var service = CreateService(input => input);
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            INeuralEvalService batch = service;
            await Assert.ThrowsAsync<ArgumentNullException>(() => batch.PredictBatchAsync(null!, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() => batch.PredictBatchAsync([], TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() => batch.PredictBatchAsync([[1], [2], [3], [4], [5]], TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() => batch.PredictBatchAsync([[1, 2]], TestContext.Current.CancellationToken));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task RejectsAnExtractorWidthMismatchRatherThanPaddingWithZeros()
    {
        // Arrange
        var backend = FakeNetInferenceBackend.WithOutputs(1, 2, (input, _) => input);
        var extractor = new Mock<IFeatureVectorExtractor>();
        extractor.SetupGet(value => value.FeatureCount).Returns(2);
        extractor.Setup(value => value.Extract(It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>()))
            .Returns([1f]);
        using var service = new BatchedNeuralEvalService(backend, extractor.Object, 4);
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();

            // Act & Assert
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.PredictAsync(new NormalizedEvalResultModel(), board, true, TestContext.Current.CancellationToken));
            Assert.Equal(0, backend.Runs);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void RejectsABackendThatExpectsADifferentFeatureCount()
    {
        // Arrange
        using var backend = FakeNetInferenceBackend.WithOutputs(1, 3, (input, _) => input);

        // Act & Assert
        Assert.Throws<ArgumentException>(() => new BatchedNeuralEvalService(backend, CreateExtractor(2), 4));
    }

    [Fact]
    public void DisposeReleasesTheOwnedBackendOnce()
    {
        // Arrange
        var backend = FakeNetInferenceBackend.WithOutputs(1, 1, (input, _) => input);
        var service = new BatchedNeuralEvalService(backend, CreateExtractor(1), 4);

        // Act
        service.Dispose();
        service.Dispose();

        // Assert
        Assert.True(backend.IsDisposed);
    }

    [Fact]
    public async Task ForwardFailureFaultsTheGroupAndWorkerRemainsUsable()
    {
        var calls = 0;
        using var service = CreateService(input =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new InvalidDataException("Model failed.");
            return input;
        });
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            INeuralEvalService batch = service;
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => batch.PredictBatchAsync([[1], [2]], TestContext.Current.CancellationToken));
            Assert.Equal("Model failed.", error.Message);
            var results = await batch.PredictBatchAsync([[3], [4]], TestContext.Current.CancellationToken);
            AssertRow(results[0], 3, 1);
            AssertRow(results[1], 4, 1);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SinglePredictionPreservesTheOriginalForwardException()
    {
        var failure = new InvalidDataException("Expected model failure.");
        using var service = CreateService(_ => throw failure);
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
            var actual = await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.PredictAsync(new NormalizedEvalResultModel(), board, true, TestContext.Current.CancellationToken));
            Assert.Same(failure, actual);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AQueuedSingleIsServedBeforeTheNextChunkOfALargeCaller()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var calls = new List<float[]>();
        using var service = CreateService(markers =>
        {
            calls.Add(markers);
            if (markers.Contains(1f))
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Test did not release the first forward pass.");
            }
            return markers;
        });
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            INeuralEvalService batch = service;
            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
            var bulk = SendChunks();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var single = service.PredictAsync(new NormalizedEvalResultModel { BlotCount = 99 }, board, true, TestContext.Current.CancellationToken);
            release.Set();
            AssertRow(await single.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), 99, 1);
            await bulk.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(calls.FindIndex(rows => rows.Contains(99f)) < calls.FindIndex(rows => rows.Contains(5f)));

            async Task SendChunks()
            {
                await batch.PredictBatchAsync([[1], [2], [3], [4]], TestContext.Current.CancellationToken);
                await batch.PredictBatchAsync([[5], [6], [7], [8]], TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            release.Set();
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StopCompletesQueuedGroupsAndRejectsNewWork()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var service = CreateService(input =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Test did not release inference.");
            return input;
        });
        await service.StartAsync(TestContext.Current.CancellationToken);
        INeuralEvalService batch = service;
        try
        {
            var active = batch.PredictBatchAsync([[1], [2], [3], [4]], TestContext.Current.CancellationToken);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var queued = batch.PredictBatchAsync([[5]], TestContext.Current.CancellationToken);
            var stopping = service.StopAsync(CancellationToken.None);
            release.Set();
            await active.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await stopping.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            await Assert.ThrowsAsync<InvalidOperationException>(() => batch.PredictBatchAsync([[6]], TestContext.Current.CancellationToken));
        }
        finally
        {
            release.Set();
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CancellingWorkerCompletesQueuedAndBackpressuredCallers()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var service = CreateService(input =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Test did not release inference.");
            return input;
        });
        await service.StartAsync(cancellation.Token);
        try
        {
            INeuralEvalService batch = service;
            var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
            var active = batch.PredictBatchAsync([[1], [2], [3], [4]], TestContext.Current.CancellationToken);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var singles = Enumerable.Range(0, 40)
                .Select(_ => service.PredictAsync(new NormalizedEvalResultModel(), board, true, TestContext.Current.CancellationToken)).ToArray();
            var groups = Enumerable.Range(0, 40).Select(_ => batch.PredictBatchAsync([[5]], TestContext.Current.CancellationToken)).ToArray();
            await cancellation.CancelAsync();
            release.Set();
            await active.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            foreach (var single in singles)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => single);
            foreach (var group in groups)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => group);
        }
        finally
        {
            release.Set();
            await service.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Creates a service with one feature per row whose fake network maps the input markers to output values.
    /// </summary>
    private static BatchedNeuralEvalService CreateService(Func<float[], float[]> forward, int width = 1)
    {
        var backend = FakeNetInferenceBackend.WithOutputs(width, 1, (input, _) => forward(input));
        return new BatchedNeuralEvalService(backend, CreateExtractor(1), 4);
    }

    private static IFeatureVectorExtractor CreateExtractor(int featureCount)
    {
        var extractor = new Mock<IFeatureVectorExtractor>();
        extractor.SetupGet(value => value.FeatureCount).Returns(featureCount);
        extractor.Setup(value => value.Extract(It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>()))
            .Returns((NormalizedEvalResultModel model, IBoardModel _, bool _) => new[] { (float)model.BlotCount });
        return extractor.Object;
    }

    private static void AssertRow(float[] result, float marker, int width)
    {
        Assert.Equal(5, result.Length);
        float[] expected = width switch
        {
            1 => [marker, 0, 0, 0, 0],
            3 => [marker, marker + 1, 0, marker + 2, 0],
            _ => [marker, marker + 1, marker + 2, marker + 3, marker + 4]
        };
        Assert.Equal(expected, result);
    }
}
