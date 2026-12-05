using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Onnx.Services;
using GammonX.Mars.NN.TorchSharp.Tests.Data;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Tests.Services;

public class OnnxEvalServiceFactoryTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public async Task CreatedServicePredictsTheExportedReference(GameModus modus)
    {
        // Arrange
        var directory = Path.Combine("Data", "NeuralNets", modus.ToString());
        var fixture = ModelParityFixture.Load(Path.Combine(directory, ModelParityFixture.FileName));
        using var service = OnnxEvalServiceFactory.Create(modus, Path.Combine(directory, "training_net.onnx"));
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            // Act
            var predictions = await service.PredictBatchAsync(fixture.Inputs, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(fixture.Inputs.Length, predictions.Length);
            for (var row = 0; row < predictions.Length; row++)
            {
                var expected = GameOutcomeModel.ToCanonical(fixture.Expected[row]);
                Assert.Equal(5, predictions[row].Length);
                for (var head = 0; head < expected.Length; head++)
                {
                    Assert.InRange(Math.Abs(predictions[row][head] - expected[head]), 0f, fixture.Tolerance);
                }
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CreatesTheServiceFromAStream()
    {
        // Arrange
        var directory = Path.Combine("Data", "NeuralNets", nameof(GameModus.Fevga));
        var fixture = ModelParityFixture.Load(Path.Combine(directory, ModelParityFixture.FileName));
        await using var stream = File.OpenRead(Path.Combine(directory, "training_net.onnx"));
        using var service = OnnxEvalServiceFactory.Create(GameModus.Fevga, stream, "training_net.onnx", maxBatchSize: 4);
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            // Act
            var prediction = await service.PredictBatchAsync([fixture.Inputs[1]], TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(4, service.MaxBatchSize);
            var expected = GameOutcomeModel.ToCanonical(fixture.Expected[1]);
            for (var head = 0; head < expected.Length; head++)
            {
                Assert.InRange(Math.Abs(prediction[0][head] - expected[head]), 0f, fixture.Tolerance);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }
}
