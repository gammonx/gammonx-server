using GammonX.Mars.NN.Onnx.Nets;
using GammonX.Mars.NN.TorchSharp.Tests.Data;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Tests.Nets;

/// <summary>
/// Verifies every embedded ONNX model against the PyTorch reference written by <c>scripts/mars-onnx-export</c>.
/// </summary>
/// <remarks>
/// <c>GammonX.Mars.NN.TorchSharp.Tests</c> checks the same fixtures against the TorchSharp models,
/// so both backends agree within twice the fixture tolerance.
/// </remarks>
public class ModelParityTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public void OnnxModelMatchesTheExportedReference(GameModus modus)
    {
        // Arrange
        var directory = Path.Combine("Data", "NeuralNets", modus.ToString());
        var fixture = ModelParityFixture.Load(Path.Combine(directory, ModelParityFixture.FileName));
        using var backend = OnnxInferenceBackend.Load(modus, Path.Combine(directory, "training_net.onnx"));
        var output = new float[fixture.Inputs.Length * fixture.OutputCount];

        // Act
        backend.Run(fixture.FlattenInputs(), fixture.Inputs.Length, output);

        // Assert
        Assert.Equal(1, fixture.ContractVersion);
        Assert.Equal(modus, fixture.Modus);
        // a regenerated .dat or fixture without a regenerated .onnx is detected here
        Assert.Equal(fixture.SourceSha256, backend.SourceSha256);
        Assert.Equal(fixture.FeatureCount, backend.FeatureCount);
        Assert.Equal(fixture.OutputCount, backend.Metadata.OutputCount);
        fixture.AssertMatches(output);
    }
}
