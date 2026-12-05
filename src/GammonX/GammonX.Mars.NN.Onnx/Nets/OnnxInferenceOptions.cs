namespace GammonX.Mars.NN.Onnx.Nets
{
    /// <summary>
    /// Configures the ONNX Runtime session of an <see cref="OnnxInferenceBackend"/>.
    /// </summary>
    public sealed class OnnxInferenceOptions
    {
        /// <summary>
        /// Gets or sets the positive number of intra-op threads per session. Defaults to one thread.
        /// </summary>
        /// <remarks>
        /// With one thread, ONNX Runtime runs each forward pass on the calling worker thread without a thread pool.
        /// </remarks>
        public int IntraOpThreads { get; set; } = 1;

        /// <summary>
        /// Gets or sets a value indicating whether idle intra-op threads busy-wait for work. Defaults to <c>false</c>.
        /// </summary>
        /// <remarks>
        /// Spinning lowers the latency of the next forward pass but burns CPU between batches; it has no effect with one thread.
        /// </remarks>
        public bool AllowSpinning { get; set; }
    }
}
