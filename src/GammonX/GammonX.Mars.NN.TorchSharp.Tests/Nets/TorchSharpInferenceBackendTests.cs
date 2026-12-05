using System.Runtime.InteropServices;

using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Nets;

using GammonX.Models.Enums;

using Moq;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Nets;

[Collection(nameof(PerformanceTestCollection))]
public class TorchSharpInferenceBackendTests
{
    [Fact]
    public void CpuStorageWritesAndNarrowViewsHaveTheRequiredOwnership()
    {
        using var storage = empty([4, 3], dtype: ScalarType.Float32, device: CPU);
        MemoryMarshal.Cast<byte, float>(storage.bytes).Fill(99f);
        using (var view = storage.narrow(0, 0, 1))
        {
            new[] { 1f, 2f, 3f }.AsSpan().CopyTo(MemoryMarshal.Cast<byte, float>(storage.bytes));
            Assert.Equal(new long[] { 1, 3 }, view.shape);
            Assert.Equal(new[] { 1f, 2f, 3f }, view.data<float>().ToArray());
            Assert.True(view.is_contiguous());
        }
        Assert.False(storage.IsInvalid);
        Assert.Equal(12, storage.numel());
    }

    [Theory]
    [InlineData(216)]
    [InlineData(266)]
    public void AlternatingFullAndPartialBatchesUseOnlyCurrentRows(int featureCount)
    {
        // Arrange
        var seenInputs = new List<Tensor>();
        var model = CreateModel(5, featureCount, input =>
        {
            Assert.Equal(featureCount, input.shape[1]);
            seenInputs.Add(input);
            using var firstFive = input.narrow(1, 0, 5);
            return firstFive.contiguous();
        });
        using var backend = new TorchSharpInferenceBackend(model.Object, CPU);
        var marker = 0;

        foreach (var count in new[] { 4, 1, 3, 2, 4, 1 })
        {
            var rows = Enumerable.Range(0, count).SelectMany(_ =>
            {
                var value = ++marker * 100;
                return Enumerable.Range(0, featureCount).Select(column => (float)(value + column));
            }).ToArray();
            var output = new float[count * 5];

            // Act
            backend.Run(rows, count, output);

            // Assert
            for (var row = 0; row < count; row++)
            {
                Assert.Equal(rows.Skip(row * featureCount).Take(5), output.Skip(row * 5).Take(5));
            }
        }

        Assert.All(seenInputs, input => Assert.True(input.IsInvalid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposingTheServiceReleasesTheBackendTensors(bool failForward)
    {
        // Arrange
        using var initialization = empty([1], dtype: ScalarType.Float32, device: CPU);
        // Exclude pending finalizers from earlier tests when checking the native-handle balance.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var tensorsBefore = Tensor.TotalCount;
        var model = CreateModel(1, 1, input => failForward
            ? throw new InvalidDataException("Expected failure.")
            : input.clone());
        var service = new BatchedNeuralEvalService(new TorchSharpInferenceBackend(model.Object, CPU), CreateExtractor(1), 4);
        await service.StartAsync(TestContext.Current.CancellationToken);

        // Act
        try
        {
            if (failForward)
                await Assert.ThrowsAsync<InvalidDataException>(() => service.PredictBatchAsync([[1], [2]], TestContext.Current.CancellationToken));
            else
                Assert.Equal(2, (await service.PredictBatchAsync([[1], [2]], TestContext.Current.CancellationToken)).Length);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }

        // Assert
        Assert.Equal(tensorsBefore, Tensor.TotalCount);
        model.Verify(value => value.Dispose(), Times.Once);
    }

    [Fact]
    public void AcceptsAFlatOutputForSingleHeadModels()
    {
        // Arrange
        var model = CreateModel(1, 1, input => input.flatten());
        using var backend = new TorchSharpInferenceBackend(model.Object, CPU);
        var output = new float[3];

        // Act
        backend.Run([4f, 5f, 6f], 3, output);

        // Assert
        Assert.Equal(new[] { 4f, 5f, 6f }, output);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void WritesEveryHeadInPhysicalOrder(int width)
    {
        // Arrange
        var model = CreateModel(width, 1, input =>
        {
            var markers = input.data<float>().ToArray();
            var values = markers.SelectMany(marker => Enumerable.Range(0, width).Select(column => marker + column)).ToArray();
            return tensor(values, [markers.Length, width]);
        });
        using var backend = new TorchSharpInferenceBackend(model.Object, CPU);
        var output = new float[2 * width];

        // Act
        backend.Run([10f, 20f], 2, output);

        // Assert
        var expected = new[] { 10f, 20f }.SelectMany(marker => Enumerable.Range(0, width).Select(column => marker + column));
        Assert.Equal(expected, output);
    }

    [Fact]
    public void RejectsAnOutputThatDoesNotMatchTheMetadata()
    {
        // Arrange
        var model = CreateModel(1, 1, _ => tensor(new float[6], [2, 3]));
        using var backend = new TorchSharpInferenceBackend(model.Object, CPU);

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => backend.Run([1f, 2f], 2, new float[2]));
    }

    [Fact]
    public void RejectsInputAndOutputSpansOfTheWrongLength()
    {
        // Arrange
        var model = CreateModel(1, 2, input => input.clone());
        using var backend = new TorchSharpInferenceBackend(model.Object, CPU);

        // Act & Assert
        Assert.Throws<ArgumentException>(() => backend.Run([1f, 2f, 3f], 2, new float[2]));
        Assert.Throws<ArgumentException>(() => backend.Run([1f, 2f, 3f, 4f], 2, new float[3]));
        model.Verify(value => value.Forward(It.IsAny<Tensor>()), Times.Never);
    }

    [Fact]
    public void DisposeReleasesTheModelOnceAndRejectsFurtherRuns()
    {
        // Arrange
        var model = CreateModel(1, 1, input => input.clone());
        var backend = new TorchSharpInferenceBackend(model.Object, CPU);

        // Act
        backend.Dispose();
        backend.Dispose();

        // Assert
        model.Verify(value => value.Dispose(), Times.Once);
        Assert.Throws<ObjectDisposedException>(() => backend.Run([1f], 1, new float[1]));
    }

    [Theory]
    [InlineData(GameModus.Backgammon, 216, 5)]
    [InlineData(GameModus.Fevga, 216, 3)]
    [InlineData(GameModus.Plakoto, 266, 3)]
    public void LoadsTheEmbeddedModelLayout(GameModus modus, int featureCount, int outputCount)
    {
        // Arrange
        var path = Path.Combine("Data", "NeuralNets", modus.ToString(), "training_net.dat");

        // Act
        using var backend = TorchSharpInferenceBackend.Load(modus, path, CPU);
        var output = new float[outputCount];
        backend.Run(new float[featureCount], 1, output);

        // Assert
        Assert.Equal(featureCount, backend.FeatureCount);
        Assert.Equal(outputCount, backend.Metadata.OutputCount);
        Assert.All(output, value => Assert.InRange(value, 0f, 1f));
    }

    private static Mock<INetModel> CreateModel(int width, int featureCount, Func<Tensor, Tensor> forward)
    {
        var metadata = width switch
        {
            1 => new NetModelMetadata(2, GameModus.Fevga, GameOutcomeOutputMode.LegacyIndependentSigmoid, NetArchitecture.A),
            3 => new NetModelMetadata(2, GameModus.Fevga, GameOutcomeOutputMode.MonotonicCumulative, NetArchitecture.B),
            _ => new NetModelMetadata(2, GameModus.Backgammon, GameOutcomeOutputMode.LegacyIndependentSigmoid, NetArchitecture.A)
        };
        var model = new Mock<INetModel>();
        model.SetupGet(value => value.Metadata).Returns(metadata);
        model.SetupGet(value => value.FeatureCount).Returns(featureCount);
        model.Setup(value => value.Forward(It.IsAny<Tensor>())).Returns(forward);
        return model;
    }

    private static IFeatureVectorExtractor CreateExtractor(int featureCount)
    {
        var extractor = new Mock<IFeatureVectorExtractor>();
        extractor.SetupGet(value => value.FeatureCount).Returns(featureCount);
        return extractor.Object;
    }
}
