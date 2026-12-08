namespace GammonX.Mars.NN.Nets
{
    /// <summary>
    /// Evaluates batches of feature rows with a loaded neural network.
    /// </summary>
    /// <remarks>
    /// A backend is driven by a single inference worker and does not need to support concurrent <see cref="Run"/> calls.
    /// Output values are written in the physical head order of the network, see <see cref="NetModelMetadata.OutputCount"/>.
    /// </remarks>
    public interface INetInferenceBackend : IDisposable
    {
        /// <summary>
        /// Gets the metadata of the loaded network, including its physical output width.
        /// </summary>
        NetModelMetadata Metadata { get; }

        /// <summary>
        /// Gets the number of input features per row.
        /// </summary>
        int FeatureCount { get; }

        /// <summary>
        /// Evaluates <paramref name="rowCount"/> rows and writes <c>rowCount * Metadata.OutputCount</c> values to <paramref name="output"/>.
        /// </summary>
        /// <param name="input">The row-major input of exactly <c>rowCount * FeatureCount</c> values.</param>
        /// <param name="rowCount">The positive number of rows to evaluate.</param>
        /// <param name="output">The destination of exactly <c>rowCount * Metadata.OutputCount</c> values.</param>
        /// <exception cref="ArgumentException">The input or output length does not match <paramref name="rowCount"/>.</exception>
        /// <exception cref="InvalidDataException">The network returned an output that does not match its metadata.</exception>
        void Run(ReadOnlySpan<float> input, int rowCount, Span<float> output);
    }
}
