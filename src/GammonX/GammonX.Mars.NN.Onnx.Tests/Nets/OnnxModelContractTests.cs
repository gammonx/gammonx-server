using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Onnx.Nets;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Tests.Nets;

public class OnnxModelContractTests
{
    private const string BackgammonMetadata = """
        {
          "FormatVersion": 2,
          "Modus": "Backgammon",
          "OutputMode": "MonotonicCumulative",
          "Architecture": "B",
          "Name": "training_net.dat"
        }
        """;

    private const string SourceSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ReadsTheConvertedMetadata()
    {
        // Arrange
        var customMetadata = CreateMetadata();

        // Act
        var (metadata, sourceSha256) = OnnxModelContract.ReadMetadata(customMetadata, GameModus.Backgammon, "model.onnx");

        // Assert
        Assert.Equal(GameModus.Backgammon, metadata.Modus);
        Assert.Equal(NetArchitecture.B, metadata.Architecture);
        Assert.Equal(GameOutcomeOutputMode.MonotonicCumulative, metadata.OutputMode);
        Assert.Equal("training_net.dat", metadata.Name);
        Assert.Equal(SourceSha256, sourceSha256);
    }

    [Theory]
    [InlineData(OnnxModelContract.ContractVersionKey)]
    [InlineData(OnnxModelContract.NetMetadataKey)]
    [InlineData(OnnxModelContract.SourceSha256Key)]
    public void RejectsAModelWithoutRequiredMetadata(string missingKey)
    {
        // Arrange
        var customMetadata = CreateMetadata();
        customMetadata.Remove(missingKey);

        // Act & Assert
        var error = Assert.Throws<InvalidDataException>(() => OnnxModelContract.ReadMetadata(customMetadata, GameModus.Backgammon, "model.onnx"));
        Assert.Contains(missingKey, error.Message);
    }

    [Fact]
    public void RejectsAnUnsupportedContractVersion()
    {
        // Arrange
        var customMetadata = CreateMetadata();
        customMetadata[OnnxModelContract.ContractVersionKey] = "2";

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => OnnxModelContract.ReadMetadata(customMetadata, GameModus.Backgammon, "model.onnx"));
    }

    [Fact]
    public void RejectsMetadataOfAnotherModus()
    {
        // Arrange
        var customMetadata = CreateMetadata();

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => OnnxModelContract.ReadMetadata(customMetadata, GameModus.Plakoto, "model.onnx"));
    }

    [Fact]
    public void ReturnsTheFeatureCountOfAValidSignature()
    {
        // Arrange
        OnnxTensorSignature[] inputs = [new(OnnxModelContract.InputName, true, [-1, 216])];
        OnnxTensorSignature[] outputs = [new(OnnxModelContract.OutputName, true, [-1, 5])];

        // Act
        var featureCount = OnnxModelContract.ValidateSignature(inputs, outputs, 5, "model.onnx");

        // Assert
        Assert.Equal(216, featureCount);
    }

    [Theory]
    [InlineData("wrong input name")]
    [InlineData("two inputs")]
    [InlineData("fixed batch dimension")]
    [InlineData("symbolic feature dimension")]
    [InlineData("not a float tensor")]
    [InlineData("rank one output")]
    [InlineData("output width differs from the metadata")]
    [InlineData("wrong output name")]
    public void RejectsSignaturesThatBreakTheContract(string scenario)
    {
        // Arrange
        var (inputs, outputs) = CreateInvalidSignature(scenario);

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => OnnxModelContract.ValidateSignature(inputs, outputs, 5, "model.onnx"));
    }

    private static (OnnxTensorSignature[] Inputs, OnnxTensorSignature[] Outputs) CreateInvalidSignature(string scenario)
    {
        OnnxTensorSignature validInput = new(OnnxModelContract.InputName, true, [-1, 216]);
        OnnxTensorSignature validOutput = new(OnnxModelContract.OutputName, true, [-1, 5]);
        return scenario switch
        {
            "wrong input name" => ([validInput with { Name = "input" }], [validOutput]),
            "two inputs" => ([validInput, new OnnxTensorSignature("extra", true, [-1, 1])], [validOutput]),
            "fixed batch dimension" => ([validInput with { Dimensions = [2, 216] }], [validOutput]),
            "symbolic feature dimension" => ([validInput with { Dimensions = [-1, -1] }], [validOutput]),
            "not a float tensor" => ([validInput with { IsFloatTensor = false }], [validOutput]),
            "rank one output" => ([validInput], [validOutput with { Dimensions = [-1] }]),
            "output width differs from the metadata" => ([validInput], [validOutput with { Dimensions = [-1, 3] }]),
            "wrong output name" => ([validInput], [validOutput with { Name = "output" }]),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
    }

    private static Dictionary<string, string> CreateMetadata()
    {
        return new Dictionary<string, string>
        {
            [OnnxModelContract.ContractVersionKey] = "1",
            [OnnxModelContract.NetMetadataKey] = BackgammonMetadata,
            [OnnxModelContract.SourceSha256Key] = SourceSha256
        };
    }
}
