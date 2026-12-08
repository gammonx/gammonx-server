using System.Reflection;

using GammonX.Mars.NN.Onnx.Nets;
using GammonX.Mars.NN.Onnx.Services;
using GammonX.Mars.NN.Services;

using GammonX.Models.Enums;

using Serilog;

namespace GammonX.Mars.Server;

/// <summary>
/// Loads the ONNX models embedded at <c>NeuralNets/{modus}/training_net.onnx</c> in this assembly.
/// </summary>
internal static class EmbeddedNeuralNets
{
    private const string ModelFileName = "training_net.onnx";

    /// <summary>
    /// Loads the embedded model of the specified modus into a batching service that is not started yet.
    /// </summary>
    /// <param name="assembly">The assembly that embeds the models.</param>
    /// <param name="modus">The game modus.</param>
    /// <param name="options">The ONNX Runtime session options.</param>
    /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
    /// <returns>The service, or <c>null</c> if no model is embedded for the modus.</returns>
    public static BatchedNeuralEvalService? Load(Assembly assembly, GameModus modus, OnnxInferenceOptions options, int maxBatchSize)
    {
        var resourceName = $"GammonX.Mars.Server.NeuralNets.{modus}.{ModelFileName}";
        using var modelStream = assembly.GetManifestResourceStream(resourceName);
        if (modelStream is null)
        {
            Log.Warning("Neural net model missing for {Modus}. Falling back to linear model.", modus);
            return null;
        }

        return OnnxEvalServiceFactory.Create(modus, modelStream, ModelFileName, options, maxBatchSize);
    }
}
