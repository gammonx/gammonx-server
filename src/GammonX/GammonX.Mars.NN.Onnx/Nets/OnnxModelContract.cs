using System.Text;

using GammonX.Mars.NN.Nets;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Nets
{
    /// <summary>
    /// Describes one input or output tensor of an ONNX model.
    /// </summary>
    /// <param name="Name">The tensor name.</param>
    /// <param name="IsFloatTensor">Indicates whether the value is a float32 tensor.</param>
    /// <param name="Dimensions">The dimensions; symbolic dimensions are negative.</param>
    internal readonly record struct OnnxTensorSignature(string Name, bool IsFloatTensor, int[] Dimensions);

    /// <summary>
    /// Validates ONNX models against the contract written by <c>scripts/mars-onnx-export</c>.
    /// </summary>
    internal static class OnnxModelContract
    {
        /// <summary>
        /// The contract version this assembly reads.
        /// </summary>
        public const int Version = 1;

        public const string InputName = "features";

        public const string OutputName = "outcomes";

        public const string ContractVersionKey = "gammonx.contract_version";

        public const string NetMetadataKey = "gammonx.net_metadata";

        public const string SourceSha256Key = "gammonx.source_sha256";

        /// <summary>
        /// Reads and validates the custom metadata of an ONNX model.
        /// </summary>
        /// <param name="customMetadata">The custom metadata map of the model.</param>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelName">The model name used in error messages.</param>
        /// <returns>The net metadata and the SHA-256 hash of the source model.</returns>
        /// <exception cref="InvalidDataException">A key is missing, the contract version is unsupported, or the metadata is invalid.</exception>
        public static (NetModelMetadata Metadata, string SourceSha256) ReadMetadata(
            IReadOnlyDictionary<string, string> customMetadata,
            GameModus modus,
            string modelName)
        {
            var contractVersion = Require(customMetadata, ContractVersionKey, modelName);
            var supportedVersion = contractVersion == Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!supportedVersion)
            {
                throw new InvalidDataException($"Model '{modelName}' uses ONNX contract version '{contractVersion}'; expected {Version}.");
            }

            var json = Require(customMetadata, NetMetadataKey, modelName);
            var sourceSha256 = Require(customMetadata, SourceSha256Key, modelName);

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var metadata = NetModelMetadata.ReadOrLegacy(stream, modus, $"{modelName}:{NetMetadataKey}");
            return (metadata, sourceSha256);
        }

        /// <summary>
        /// Validates the input and output signature against the metadata.
        /// </summary>
        /// <param name="inputs">The model inputs.</param>
        /// <param name="outputs">The model outputs.</param>
        /// <param name="outputCount">The physical output width defined by the metadata.</param>
        /// <param name="modelName">The model name used in error messages.</param>
        /// <returns>The number of input features per row.</returns>
        /// <exception cref="InvalidDataException">The signature does not match the contract.</exception>
        public static int ValidateSignature(
            IReadOnlyList<OnnxTensorSignature> inputs,
            IReadOnlyList<OnnxTensorSignature> outputs,
            int outputCount,
            string modelName)
        {
            var input = Single(inputs, InputName, "input", modelName);
            var output = Single(outputs, OutputName, "output", modelName);

            var featureCount = input.Dimensions[1];
            var validFeatureCount = featureCount > 0;
            if (!validFeatureCount)
            {
                throw new InvalidDataException($"Model '{modelName}' must declare a fixed feature count for '{InputName}'.");
            }

            var matchesOutputCount = output.Dimensions[1] == outputCount;
            if (!matchesOutputCount)
            {
                throw new InvalidDataException(
                    $"Model '{modelName}' returns {output.Dimensions[1]} values per row, but its metadata requires {outputCount}.");
            }

            return featureCount;
        }

        private static string Require(IReadOnlyDictionary<string, string> customMetadata, string key, string modelName)
        {
            var hasValue = customMetadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);
            if (!hasValue)
            {
                throw new InvalidDataException($"Model '{modelName}' has no '{key}' metadata. Convert it with scripts/mars-onnx-export.");
            }

            return value!;
        }

        private static OnnxTensorSignature Single(IReadOnlyList<OnnxTensorSignature> values, string name, string kind, string modelName)
        {
            var hasSingleValue = values.Count == 1 && values[0].Name == name;
            if (!hasSingleValue)
            {
                var names = string.Join(", ", values.Select(value => value.Name));
                throw new InvalidDataException($"Model '{modelName}' must have exactly one {kind} '{name}', found [{names}].");
            }

            var value = values[0];
            // the batch dimension is symbolic (negative) so that one session serves every batch size
            var hasBatchedShape = value.IsFloatTensor && value.Dimensions.Length == 2 && value.Dimensions[0] < 0;
            if (!hasBatchedShape)
            {
                throw new InvalidDataException(
                    $"Model '{modelName}' must declare '{name}' as a float32 tensor [batch, n], found [{string.Join(", ", value.Dimensions)}].");
            }

            return value;
        }
    }
}
