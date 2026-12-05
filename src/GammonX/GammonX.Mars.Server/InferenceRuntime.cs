using System.Globalization;

using GammonX.Mars.NN.Onnx.Nets;

namespace GammonX.Mars.Server;

/// <summary>
/// Reads the ONNX Runtime session settings of the embedded models from the environment.
/// </summary>
internal static class InferenceRuntime
{
    // read once, so every host of a process (tests start several) uses the same settings
    private static readonly Lazy<OnnxInferenceOptions> Options = new(() => new OnnxInferenceOptions
    {
        // MKL_NUM_THREADS overrides OMP_NUM_THREADS (libtorch's precedence), so existing deployments keep their meaning
        IntraOpThreads = ReadThreadCount("MKL_NUM_THREADS") ?? ReadThreadCount("OMP_NUM_THREADS") ?? 1
    });

    /// <summary>
    /// Returns the session options for every embedded model.
    /// </summary>
    /// <returns>The options; the same instance on every call. Callers must not modify it.</returns>
    /// <exception cref="InvalidOperationException">A thread variable is set but is not a positive integer.</exception>
    public static OnnxInferenceOptions Initialize()
    {
        return Options.Value;
    }

    private static int? ReadThreadCount(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value is null)
        {
            return null;
        }

        var isPositive = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0;
        if (!isPositive)
        {
            throw new InvalidOperationException($"{name} must be a positive integer.");
        }

        return count;
    }
}
