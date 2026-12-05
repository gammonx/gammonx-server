using GammonX.Mars.NN.Nets;

using System.Runtime.InteropServices;

using GammonX.Models.Enums;

using TorchSharp;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Nets
{
    /// <summary>
    /// Runs a TorchSharp <see cref="INetModel"/> as an <see cref="INetInferenceBackend"/>.
    /// </summary>
    /// <remarks>
    /// The backend owns and disposes the model. On the CPU it reuses one input tensor that grows to the largest batch seen.
    /// </remarks>
    public sealed class TorchSharpInferenceBackend : INetInferenceBackend
    {
        private readonly INetModel _model;
        private readonly Device _device;
        private Tensor? _inputStorage;
        // tracked separately because reading Tensor.shape allocates on every call
        private int _inputCapacity;
        private int _disposed;

        // <inheritdoc />
        public NetModelMetadata Metadata => _model.Metadata;

        // <inheritdoc />
        public int FeatureCount => _model.FeatureCount;

        /// <summary>
        /// Initializes a backend for a loaded model and switches the model to evaluation mode.
        /// </summary>
        /// <param name="model">The model to run. The backend takes ownership of it.</param>
        /// <param name="device">The device the model parameters are located on.</param>
        public TorchSharpInferenceBackend(INetModel model, Device device)
        {
            ArgumentNullException.ThrowIfNull(model);
            ArgumentNullException.ThrowIfNull(device);

            _model = model;
            _device = device;
            _model.Eval();
        }

        /// <summary>
        /// Loads a model and its metadata sidecar from the specified file location.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelPath">The path to the <c>.dat</c> model file.</param>
        /// <param name="device">The device to load the model on.</param>
        /// <returns>The backend that owns the loaded model.</returns>
        public static TorchSharpInferenceBackend Load(GameModus modus, string modelPath, Device device)
        {
            var model = NetModelFactory.CreateForModel(modus, modelPath, device);
            return Create(model, device);
        }

        /// <summary>
        /// Loads a model from weight and metadata streams, including embedded resources.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelStream">The stream with the <c>.dat</c> weights.</param>
        /// <param name="metadataStream">The stream with the metadata sidecar, or <c>null</c> for legacy models.</param>
        /// <param name="modelName">The model file name, used for metadata and error messages.</param>
        /// <param name="device">The device to load the model on.</param>
        /// <returns>The backend that owns the loaded model.</returns>
        public static TorchSharpInferenceBackend Load(GameModus modus, Stream modelStream, Stream? metadataStream, string modelName, Device device)
        {
            var model = NetModelFactory.CreateForModel(modus, modelStream, metadataStream, device, modelName);
            return Create(model, device);
        }

        // <inheritdoc />
        public void Run(ReadOnlySpan<float> input, int rowCount, Span<float> output)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowCount);

            var featureCount = FeatureCount;
            var outputCount = Metadata.OutputCount;
            if (input.Length != rowCount * featureCount)
            {
                throw new ArgumentException($"The input must contain {rowCount * featureCount} values.", nameof(input));
            }

            if (output.Length != rowCount * outputCount)
            {
                throw new ArgumentException($"The output must have room for {rowCount * outputCount} values.", nameof(output));
            }

            using var batch = PrepareInput(input, rowCount, featureCount);
            using var _ = no_grad();
            using var prediction = _model.Forward(batch);

            // we perform one GPU-to-CPU transfer and one synchronization for the whole batch.
            using var cpuPrediction = prediction.to(CPU);
            var values = cpuPrediction.data<float>().ToArray();

            var shape = prediction.shape;
            if (shape.Length != 1 && shape.Length != 2)
            {
                throw new InvalidDataException("Inference output must have one, three, or five values for every input row.");
            }

            var width = shape.Length == 1 ? 1 : checked((int)shape[^1]);
            var matchesMetadata = shape[0] == rowCount && width == outputCount && values.Length == output.Length;
            if (!matchesMetadata)
            {
                throw new InvalidDataException("Inference output must have one, three, or five values for every input row.");
            }

            values.CopyTo(output);
        }

        // <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _inputStorage?.Dispose();
            _model.Dispose();
        }

        private static TorchSharpInferenceBackend Create(INetModel model, Device device)
        {
            try
            {
                return new TorchSharpInferenceBackend(model, device);
            }
            catch
            {
                model.Dispose();
                throw;
            }
        }

        private Tensor PrepareInput(ReadOnlySpan<float> input, int rowCount, int featureCount)
        {
            if (_device.type != DeviceType.CPU)
            {
                // TODO: we need to apply the reuse logic for GPU based tensors
                return tensor(input.ToArray(), [rowCount, featureCount], device: _device);
            }

            var hasCapacity = _inputStorage is not null && _inputCapacity >= rowCount;
            if (!hasCapacity)
            {
                _inputStorage?.Dispose();
                _inputStorage = empty(size: [rowCount, featureCount], dtype: ScalarType.Float32, device: CPU)
                    .DetachFromDisposeScope();
                _inputCapacity = rowCount;
            }

            // the forward pass and the output materialization complete before the next write to this storage.
            input.CopyTo(MemoryMarshal.Cast<byte, float>(_inputStorage!.bytes));
            return _inputStorage.narrow(0, 0, rowCount);
        }
    }
}
