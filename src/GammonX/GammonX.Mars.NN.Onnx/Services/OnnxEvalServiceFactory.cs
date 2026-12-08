using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Onnx.Nets;
using GammonX.Mars.NN.Services;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Onnx.Services
{
    /// <summary>
    /// Creates <see cref="BatchedNeuralEvalService"/> instances that run ONNX models.
    /// </summary>
    /// <remarks>
    /// The returned service is not started. Call <see cref="BatchedNeuralEvalService.StartAsync"/> before submitting predictions.
    /// </remarks>
    public static class OnnxEvalServiceFactory
    {
        /// <summary>
        /// Loads an ONNX model from the specified file location.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelPath">The path to the <c>.onnx</c> model file.</param>
        /// <param name="options">The session options, or <c>null</c> for the defaults.</param>
        /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
        /// <returns>The service that owns the loaded model.</returns>
        public static BatchedNeuralEvalService Create(
            GameModus modus,
            string modelPath,
            OnnxInferenceOptions? options = null,
            int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
        {
            var backend = OnnxInferenceBackend.Load(modus, modelPath, options);
            return CreateService(modus, backend, maxBatchSize);
        }

        /// <summary>
        /// Loads an ONNX model from a stream, including embedded resources.
        /// </summary>
        /// <param name="modus">The game modus the model must target.</param>
        /// <param name="modelStream">The stream with the <c>.onnx</c> model.</param>
        /// <param name="modelName">The model name used in error messages.</param>
        /// <param name="options">The session options, or <c>null</c> for the defaults.</param>
        /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
        /// <returns>The service that owns the loaded model.</returns>
        public static BatchedNeuralEvalService Create(
            GameModus modus,
            Stream modelStream,
            string modelName,
            OnnxInferenceOptions? options = null,
            int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
        {
            var backend = OnnxInferenceBackend.Load(modus, modelStream, modelName, options);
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
