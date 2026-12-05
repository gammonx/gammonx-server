using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Onnx.Nets;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Tests.Nets;

public class OnnxInferenceBackendTests
{
    private const float Tolerance = 1e-5f;

    [Theory]
    [InlineData(GameModus.Backgammon, 216, 5)]
    [InlineData(GameModus.Tavla, 216, 5)]
    [InlineData(GameModus.Portes, 216, 5)]
    [InlineData(GameModus.Fevga, 216, 3)]
    [InlineData(GameModus.Plakoto, 266, 3)]
    public void LoadsTheEmbeddedModelLayoutAndMetadata(GameModus modus, int featureCount, int outputCount)
    {
        // Arrange & Act
        using var backend = OnnxInferenceBackend.Load(modus, ModelPath(modus));

        // Assert
        Assert.Equal(featureCount, backend.FeatureCount);
        Assert.Equal(outputCount, backend.Metadata.OutputCount);
        Assert.Equal(modus, backend.Metadata.Modus);
        Assert.Equal(NetArchitecture.B, backend.Metadata.Architecture);
        Assert.Equal(GameOutcomeOutputMode.MonotonicCumulative, backend.Metadata.OutputMode);
        Assert.Matches("^[0-9a-f]{64}$", backend.SourceSha256);
    }

    [Fact]
    public void LoadsTheSameModelFromAStream()
    {
        // Arrange
        using var fromPath = OnnxInferenceBackend.Load(GameModus.Backgammon, ModelPath(GameModus.Backgammon));
        using var stream = File.OpenRead(ModelPath(GameModus.Backgammon));
        using var fromStream = OnnxInferenceBackend.Load(GameModus.Backgammon, stream, "training_net.onnx");
        var input = CreateRows(2, fromPath.FeatureCount, seed: 3);
        var expected = new float[2 * 5];
        var actual = new float[2 * 5];

        // Act
        fromPath.Run(input, 2, expected);
        fromStream.Run(input, 2, actual);

        // Assert
        Assert.Equal(expected, actual);
        Assert.Equal(fromPath.SourceSha256, fromStream.SourceSha256);
    }

    [Fact]
    public void RejectsAModelOfAnotherModus()
    {
        // Act & Assert
        var error = Assert.Throws<InvalidDataException>(() => OnnxInferenceBackend.Load(GameModus.Fevga, ModelPath(GameModus.Backgammon)));
        Assert.Contains("Backgammon", error.Message);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Plakoto)]
    public void BatchesOfOneAndThirtyTwoRowsMatchSingleRowPredictions(GameModus modus)
    {
        // Arrange
        using var backend = OnnxInferenceBackend.Load(modus, ModelPath(modus));
        var outputCount = backend.Metadata.OutputCount;
        var rows = CreateRows(32, backend.FeatureCount, seed: 7);
        var batched = new float[32 * outputCount];

        // Act
        backend.Run(rows, 32, batched);

        // Assert
        for (var row = 0; row < 32; row++)
        {
            var single = new float[outputCount];
            backend.Run(rows.AsSpan(row * backend.FeatureCount, backend.FeatureCount), 1, single);
            for (var head = 0; head < outputCount; head++)
            {
                Assert.InRange(Math.Abs(batched[row * outputCount + head] - single[head]), 0f, Tolerance);
            }
        }
    }

    [Fact]
    public void AlternatingBatchSizesUseOnlyTheCurrentRows()
    {
        // Arrange
        using var backend = OnnxInferenceBackend.Load(GameModus.Backgammon, ModelPath(GameModus.Backgammon));
        var seed = 11;

        foreach (var count in new[] { 4, 1, 3, 32, 2 })
        {
            var rows = CreateRows(count, backend.FeatureCount, seed++);
            var batched = new float[count * 5];

            // Act
            backend.Run(rows, count, batched);

            // Assert
            for (var row = 0; row < count; row++)
            {
                var single = new float[5];
                backend.Run(rows.AsSpan(row * backend.FeatureCount, backend.FeatureCount), 1, single);
                for (var head = 0; head < 5; head++)
                {
                    Assert.InRange(Math.Abs(batched[row * 5 + head] - single[head]), 0f, Tolerance);
                }
            }
        }
    }

    [Fact]
    public void MultipleIntraOpThreadsProduceTheSamePredictions()
    {
        // Arrange
        using var singleThreaded = OnnxInferenceBackend.Load(GameModus.Backgammon, ModelPath(GameModus.Backgammon));
        using var multiThreaded = OnnxInferenceBackend.Load(
            GameModus.Backgammon, ModelPath(GameModus.Backgammon), new OnnxInferenceOptions { IntraOpThreads = 2 });
        var rows = CreateRows(16, singleThreaded.FeatureCount, seed: 5);
        var expected = new float[16 * 5];
        var actual = new float[16 * 5];

        // Act
        singleThreaded.Run(rows, 16, expected);
        multiThreaded.Run(rows, 16, actual);

        // Assert
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.InRange(Math.Abs(expected[index] - actual[index]), 0f, Tolerance);
        }
    }

    [Fact]
    public void RejectsInputAndOutputSpansOfTheWrongLength()
    {
        // Arrange
        using var backend = OnnxInferenceBackend.Load(GameModus.Backgammon, ModelPath(GameModus.Backgammon));

        // Act & Assert
        Assert.Throws<ArgumentException>(() => backend.Run(new float[215], 1, new float[5]));
        Assert.Throws<ArgumentException>(() => backend.Run(new float[216], 1, new float[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => backend.Run([], 0, []));
    }

    [Fact]
    public void RejectsANonPositiveIntraOpThreadCount()
    {
        // Act & Assert
        Assert.Throws<ArgumentOutOfRangeException>(() => OnnxInferenceBackend.Load(
            GameModus.Backgammon, ModelPath(GameModus.Backgammon), new OnnxInferenceOptions { IntraOpThreads = 0 }));
    }

    [Fact]
    public void DisposeIsIdempotentAndRejectsFurtherRuns()
    {
        // Arrange
        var backend = OnnxInferenceBackend.Load(GameModus.Backgammon, ModelPath(GameModus.Backgammon));

        // Act
        backend.Dispose();
        backend.Dispose();

        // Assert
        Assert.Throws<ObjectDisposedException>(() => backend.Run(new float[216], 1, new float[5]));
    }

    private static string ModelPath(GameModus modus)
    {
        return Path.Combine("Data", "NeuralNets", modus.ToString(), "training_net.onnx");
    }

    private static float[] CreateRows(int rowCount, int featureCount, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, rowCount * featureCount).Select(_ => (float)random.NextDouble()).ToArray();
    }
}
