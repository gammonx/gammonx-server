using System.Globalization;

using GammonX.Mars.NN.Onnx.Nets;
using GammonX.Mars.NN.Onnx.Services;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Server.Performance.NN;

/// <summary>
/// Identifies the inference runtime of a neural benchmark.
/// </summary>
internal enum NeuralBackendKind
{
    TorchSharp,
    Onnx
}

/// <summary>
/// Creates the evaluation services of the neural benchmarks for one inference runtime.
/// </summary>
/// <remarks>
/// Both runtimes take their intra-op thread count from <c>MKL_NUM_THREADS</c>, then <c>OMP_NUM_THREADS</c>.
/// libtorch reads the variables itself at process start (default: physical cores); ONNX Runtime has no
/// process-wide setting, so the benchmark applies them to every session (default: one thread).
/// </remarks>
internal sealed class NeuralBackend
{
    private const string TorchSharpName = "torchsharp";
    private const string OnnxName = "onnx";

    private readonly int _onnxIntraOpThreads;

    /// <summary>
    /// Gets the selected inference runtime.
    /// </summary>
    public NeuralBackendKind Kind { get; }

    /// <summary>
    /// Gets the intra-op thread count of the selected runtime.
    /// </summary>
    public int IntraOpThreads => Kind == NeuralBackendKind.TorchSharp ? get_num_threads() : _onnxIntraOpThreads;

    /// <summary>
    /// Gets the inter-op thread count; ONNX Runtime runs sequentially and never uses the inter-op pool.
    /// </summary>
    public int InterOpThreads => Kind == NeuralBackendKind.TorchSharp ? get_num_interop_threads() : 1;

    private NeuralBackend(NeuralBackendKind kind, int onnxIntraOpThreads)
    {
        Kind = kind;
        _onnxIntraOpThreads = onnxIntraOpThreads;
    }

    /// <summary>
    /// Parses the <c>--backend</c> option; <c>GAMMONX_PERF_BACKEND</c> passes it to study child processes.
    /// </summary>
    /// <param name="value">The option value, or <c>null</c> to use the environment or the TorchSharp default.</param>
    /// <returns>The selected backend.</returns>
    public static NeuralBackend Parse(string? value)
    {
        value ??= Environment.GetEnvironmentVariable("GAMMONX_PERF_BACKEND") ?? TorchSharpName;
        var kind = value switch
        {
            TorchSharpName => NeuralBackendKind.TorchSharp,
            OnnxName => NeuralBackendKind.Onnx,
            _ => throw new ArgumentException($"--backend must be {TorchSharpName} or {OnnxName}.")
        };
        return new NeuralBackend(kind, ReadOnnxIntraOpThreads());
    }

    /// <summary>
    /// Creates a backend of the other runtime with the same thread configuration.
    /// </summary>
    /// <param name="kind">The runtime of the new backend.</param>
    /// <returns>The backend.</returns>
    public NeuralBackend With(NeuralBackendKind kind)
    {
        return new NeuralBackend(kind, _onnxIntraOpThreads);
    }

    /// <summary>
    /// Gets the option value that selects this backend, for study child processes.
    /// </summary>
    /// <returns>The option value.</returns>
    public string OptionValue()
    {
        return Kind == NeuralBackendKind.TorchSharp ? TorchSharpName : OnnxName;
    }

    /// <summary>
    /// Returns the path of the copied model file of the runtime.
    /// </summary>
    /// <param name="modus">The game modus of the model.</param>
    /// <returns>The <c>.dat</c> path for TorchSharp, the <c>.onnx</c> path for ONNX Runtime.</returns>
    public string ModelPath(GameModus modus)
    {
        var fileName = Kind == NeuralBackendKind.TorchSharp ? "training_net.dat" : "training_net.onnx";
        return Path.Combine(AppContext.BaseDirectory, "Data", "NeuralNets", modus.ToString(), fileName);
    }

    /// <summary>
    /// Creates a batching evaluation service for the model of the modus; the caller starts it.
    /// </summary>
    /// <param name="modus">The game modus of the model.</param>
    /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
    /// <returns>The service.</returns>
    public BatchedNeuralEvalService CreateService(GameModus modus, int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
    {
        var modelPath = ModelPath(modus);
        return Kind == NeuralBackendKind.TorchSharp
            ? TorchSharpEvalServiceFactory.Create(modus, modelPath, CPU, maxBatchSize)
            : OnnxEvalServiceFactory.Create(modus, modelPath, new OnnxInferenceOptions { IntraOpThreads = _onnxIntraOpThreads }, maxBatchSize);
    }

    /// <summary>
    /// Returns the intra-op thread count that applies on the calling worker thread.
    /// </summary>
    /// <remarks>
    /// libtorch reports the count per thread. ONNX Runtime fixes it per session and offers no query,
    /// so the configured session value is returned.
    /// </remarks>
    /// <returns>The observed or configured thread count.</returns>
    public int ObserveWorkerThreads()
    {
        return Kind == NeuralBackendKind.TorchSharp ? get_num_threads() : _onnxIntraOpThreads;
    }

    /// <summary>
    /// Describes the backend and its thread configuration as one benchmark output line.
    /// </summary>
    /// <returns>The description.</returns>
    public string Describe()
    {
        return $"Backend={OptionValue()}; IntraOpThreads={IntraOpThreads}; InterOpThreads={InterOpThreads}";
    }

    private static int ReadOnnxIntraOpThreads()
    {
        foreach (var variable in new[] { "MKL_NUM_THREADS", "OMP_NUM_THREADS" })
        {
            var text = Environment.GetEnvironmentVariable(variable);
            if (text == null)
            {
                continue;
            }

            var isPositive = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var threads) && threads > 0;
            if (!isPositive)
            {
                throw new ArgumentException($"{variable} must be a positive integer.", variable);
            }

            return threads;
        }

        return 1;
    }
}
