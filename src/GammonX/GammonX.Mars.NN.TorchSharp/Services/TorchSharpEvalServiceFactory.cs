using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Nets;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Services
{
    /// <summary>
    /// Creates <see cref="BatchedNeuralEvalService"/> instances that run TorchSharp models.
    /// </summary>
    /// <remarks>
    /// The returned service is not started. Call <see cref="BatchedNeuralEvalService.StartAsync"/> before submitting predictions.
    /// </remarks>
    public static class TorchSharpEvalServiceFactory
    {
        /// <summary>
        /// Loads a model and its metadata sidecar from the specified file location.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelPath">The path to the <c>.dat</c> model file.</param>
        /// <param name="device">The device to load the model on.</param>
        /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
        /// <returns>The service that owns the loaded model.</returns>
        public static BatchedNeuralEvalService Create(
            GameModus modus,
            string modelPath,
            Device device,
            int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
        {
            var backend = TorchSharpInferenceBackend.Load(modus, modelPath, device);
            return CreateService(modus, backend, maxBatchSize);
        }

        /// <summary>
        /// Loads a model from weight and metadata streams, including embedded resources.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelStream">The stream with the <c>.dat</c> weights.</param>
        /// <param name="metadataStream">The stream with the metadata sidecar, or <c>null</c> for legacy models.</param>
        /// <param name="modelName">The model file name, used for metadata and error messages.</param>
        /// <param name="device">The device to load the model on.</param>
        /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
        /// <returns>The service that owns the loaded model.</returns>
        public static BatchedNeuralEvalService Create(
            GameModus modus,
            Stream modelStream,
            Stream? metadataStream,
            string modelName,
            Device device,
            int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
        {
            var backend = TorchSharpInferenceBackend.Load(modus, modelStream, metadataStream, modelName, device);
            return CreateService(modus, backend, maxBatchSize);
        }

        private static BatchedNeuralEvalService CreateService(GameModus modus, INetInferenceBackend backend, int maxBatchSize)
        {
            try
            {
                var extractor = FeatureVectorExtractorFactory.Create(modus);
                return new BatchedNeuralEvalService(backend, extractor, maxBatchSize);
            }
            catch
            {
                backend.Dispose();
                throw;
            }
        }
    }
}
