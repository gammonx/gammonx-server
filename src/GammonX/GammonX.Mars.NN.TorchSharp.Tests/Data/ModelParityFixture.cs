using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.TorchSharp.Tests.Data;

/// <summary>
/// Represents a <c>training_net.parity.json</c> fixture written by <c>scripts/mars-onnx-export</c>.
/// </summary>
/// <param name="ContractVersion">The ONNX contract version the fixture was written for.</param>
/// <param name="Modus">The game modus of the model.</param>
/// <param name="SourceSha256">The SHA-256 hash of the <c>.dat</c> model the fixture was generated from.</param>
/// <param name="FeatureCount">The number of input features per row.</param>
/// <param name="OutputCount">The number of physical output heads.</param>
/// <param name="Tolerance">The maximum absolute difference allowed per output value.</param>
/// <param name="Inputs">The input rows.</param>
/// <param name="Expected">The PyTorch outputs per input row, in physical head order.</param>
internal sealed record ModelParityFixture(
    int ContractVersion,
    GameModus Modus,
    string SourceSha256,
    int FeatureCount,
    int OutputCount,
    float Tolerance,
    float[][] Inputs,
    float[][] Expected)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Gets the file name of the fixture next to each model.
    /// </summary>
    public const string FileName = "training_net.parity.json";

    /// <summary>
    /// Loads the fixture from the specified path.
    /// </summary>
    /// <param name="path">The fixture path.</param>
    /// <returns>The fixture.</returns>
    public static ModelParityFixture Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<ModelParityFixture>(stream, JsonOptions)
            ?? throw new InvalidDataException($"The parity fixture '{path}' is empty.");
    }

    /// <summary>
    /// Computes the SHA-256 hash of a file as lowercase hex, like the converter.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <returns>The lowercase hex hash.</returns>
    public static string ComputeSha256(string path)
    {
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }

    /// <summary>
    /// Returns the input rows as one row-major array.
    /// </summary>
    /// <returns>The flattened inputs.</returns>
    public float[] FlattenInputs()
    {
        return Inputs.SelectMany(row => row).ToArray();
    }

    /// <summary>
    /// Asserts that the actual row-major outputs match the expected outputs within the tolerance.
    /// </summary>
    /// <param name="actual">The row-major outputs of the backend under test.</param>
    public void AssertMatches(float[] actual)
    {
        Assert.Equal(Inputs.Length * OutputCount, actual.Length);
        for (var row = 0; row < Expected.Length; row++)
        {
            Assert.Equal(OutputCount, Expected[row].Length);
            for (var head = 0; head < OutputCount; head++)
            {
                var difference = Math.Abs(actual[row * OutputCount + head] - Expected[row][head]);
                Assert.True(difference <= Tolerance, $"Row {row}, head {head} differs by {difference:E3} (tolerance {Tolerance:E1}).");
            }
        }
    }
}
