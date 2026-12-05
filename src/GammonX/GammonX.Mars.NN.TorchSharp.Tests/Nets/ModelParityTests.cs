using GammonX.Mars.NN.TorchSharp.Nets;
using GammonX.Mars.NN.TorchSharp.Tests.Data;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Nets;

/// <summary>
/// Verifies that the PyTorch mirrors in <c>scripts/mars-onnx-export</c> reproduce the TorchSharp nets for every embedded model.
/// </summary>
[Collection(nameof(PerformanceTestCollection))]
public class ModelParityTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public void TorchSharpModelMatchesTheExportedReference(GameModus modus)
    {
        // Arrange
        var directory = Path.Combine("Data", "NeuralNets", modus.ToString());
        var modelPath = Path.Combine(directory, "training_net.dat");
        var fixture = ModelParityFixture.Load(Path.Combine(directory, ModelParityFixture.FileName));
        using var backend = TorchSharpInferenceBackend.Load(modus, modelPath, CPU);
        var output = new float[fixture.Inputs.Length * fixture.OutputCount];

        // Act
        backend.Run(fixture.FlattenInputs(), fixture.Inputs.Length, output);

        // Assert
        Assert.Equal(1, fixture.ContractVersion);
        Assert.Equal(modus, fixture.Modus);
        // a changed .dat without a regenerated fixture and .onnx is detected here
        Assert.Equal(fixture.SourceSha256, ModelParityFixture.ComputeSha256(modelPath));
        Assert.Equal(fixture.FeatureCount, backend.FeatureCount);
        Assert.Equal(fixture.OutputCount, backend.Metadata.OutputCount);
        fixture.AssertMatches(output);
    }
}
