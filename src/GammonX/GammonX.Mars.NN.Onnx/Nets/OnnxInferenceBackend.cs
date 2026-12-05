using GammonX.Mars.NN.Nets;

using GammonX.Models.Enums;

using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GammonX.Mars.NN.Onnx.Nets
{
    /// <summary>
    /// Runs an ONNX model converted by <c>scripts/mars-onnx-export</c> as an <see cref="INetInferenceBackend"/>.
    /// </summary>
    /// <remarks>
    /// The model carries its <see cref="NetModelMetadata"/>; no metadata sidecar is read.
    /// One <see cref="InferenceSession"/> is created per backend. Input and output buffers are reused,
    /// so <see cref="Run"/> must not be called concurrently on the same instance.
    /// </remarks>
    public sealed class OnnxInferenceBackend : INetInferenceBackend
    {
        private static readonly string[] InputNames = [OnnxModelContract.InputName];
        private static readonly string[] OutputNames = [OnnxModelContract.OutputName];

        private readonly InferenceSession _session;
        private readonly RunOptions _runOptions;
        private float[] _inputBuffer = [];
        private float[] _outputBuffer = [];
        private int _disposed;

        // <inheritdoc />
        public NetModelMetadata Metadata { get; }

        // <inheritdoc />
        public int FeatureCount { get; }

        /// <summary>
        /// Gets the SHA-256 hash (lowercase hex) of the TorchSharp model this ONNX model was converted from.
        /// </summary>
        public string SourceSha256 { get; }

        private OnnxInferenceBackend(InferenceSession session, NetModelMetadata metadata, int featureCount, string sourceSha256)
        {
            _session = session;
            _runOptions = new RunOptions();
            Metadata = metadata;
            FeatureCount = featureCount;
            SourceSha256 = sourceSha256;
        }

        /// <summary>
        /// Loads an ONNX model from the specified file location.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelPath">The path to the <c>.onnx</c> model file.</param>
        /// <param name="options">The session options, or <c>null</c> for the defaults.</param>
        /// <returns>The backend that owns the inference session.</returns>
        /// <exception cref="InvalidDataException">The model does not match the ONNX contract or targets another modus.</exception>
        public static OnnxInferenceBackend Load(GameModus modus, string modelPath, OnnxInferenceOptions? options = null)
        {
            var model = File.ReadAllBytes(modelPath);
            return Load(modus, model, Path.GetFileName(modelPath), options);
        }

        /// <summary>
        /// Loads an ONNX model from a stream, including embedded resources.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelStream">The stream with the <c>.onnx</c> model.</param>
        /// <param name="modelName">The model name used in error messages.</param>
        /// <param name="options">The session options, or <c>null</c> for the defaults.</param>
        /// <returns>The backend that owns the inference session.</returns>
        /// <exception cref="InvalidDataException">The model does not match the ONNX contract or targets another modus.</exception>
        public static OnnxInferenceBackend Load(GameModus modus, Stream modelStream, string modelName, OnnxInferenceOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(modelStream);

            using var buffer = new MemoryStream();
            modelStream.CopyTo(buffer);
            return Load(modus, buffer.ToArray(), modelName, options);
        }

        // <inheritdoc />
        public void Run(ReadOnlySpan<float> input, int rowCount, Span<float> output)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowCount);

            var inputLength = rowCount * FeatureCount;
            var outputLength = rowCount * Metadata.OutputCount;
            if (input.Length != inputLength)
            {
                throw new ArgumentException($"The input must contain {inputLength} values.", nameof(input));
            }

            if (output.Length != outputLength)
            {
                throw new ArgumentException($"The output must have room for {outputLength} values.", nameof(output));
            }

            EnsureCapacity(inputLength, outputLength);
            input.CopyTo(_inputBuffer);

            // the OrtValues pin views of the reused buffers, so ONNX Runtime reads and writes them without copies
            using var inputValue = OrtValue.CreateTensorValueFromMemory(
                OrtMemoryInfo.DefaultInstance, _inputBuffer.AsMemory(0, inputLength), [rowCount, FeatureCount]);
            using var outputValue = OrtValue.CreateTensorValueFromMemory(
                OrtMemoryInfo.DefaultInstance, _outputBuffer.AsMemory(0, outputLength), [rowCount, Metadata.OutputCount]);
            _session.Run(_runOptions, InputNames, [inputValue], OutputNames, [outputValue]);

            _outputBuffer.AsSpan(0, outputLength).CopyTo(output);
        }

        // <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _runOptions.Dispose();
            _session.Dispose();
        }

        private static OnnxInferenceBackend Load(GameModus modus, byte[] model, string modelName, OnnxInferenceOptions? options)
        {
            options ??= new OnnxInferenceOptions();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.IntraOpThreads);

            using var sessionOptions = CreateSessionOptions(options);
            var session = new InferenceSession(model, sessionOptions);
            try
            {
                var (metadata, sourceSha256) = OnnxModelContract.ReadMetadata(session.ModelMetadata.CustomMetadataMap, modus, modelName);
                var featureCount = OnnxModelContract.ValidateSignature(
                    Describe(session.InputMetadata),
                    Describe(session.OutputMetadata),
                    metadata.OutputCount,
                    modelName);
                return new OnnxInferenceBackend(session, metadata, featureCount, sourceSha256);
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private static SessionOptions CreateSessionOptions(OnnxInferenceOptions options)
        {
            var sessionOptions = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                IntraOpNumThreads = options.IntraOpThreads,
                // sequential execution never uses the inter-op pool
                InterOpNumThreads = 1,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING
            };
            sessionOptions.AddSessionConfigEntry("session.intra_op.allow_spinning", options.AllowSpinning ? "1" : "0");
            return sessionOptions;
        }

        private static OnnxTensorSignature[] Describe(IReadOnlyDictionary<string, NodeMetadata> values)
        {
            return values
                .Select(value => new OnnxTensorSignature(
                    value.Key,
                    value.Value.IsTensor && value.Value.ElementDataType == TensorElementType.Float,
                    value.Value.Dimensions))
                .ToArray();
        }

        private void EnsureCapacity(int inputLength, int outputLength)
        {
            if (_inputBuffer.Length < inputLength)
            {
                _inputBuffer = new float[inputLength];
            }

            if (_outputBuffer.Length < outputLength)
            {
                _outputBuffer = new float[outputLength];
            }
        }
    }
}
