using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Utils;

/// <summary>
/// Owns a started <see cref="BatchedNeuralEvalService"/> for a trained test model and stops it on disposal.
/// </summary>
internal sealed class RunningNeuralEvalService : IAsyncDisposable
{
    /// <summary>
    /// Gets the started service.
    /// </summary>
    public BatchedNeuralEvalService Service { get; }

    private RunningNeuralEvalService(BatchedNeuralEvalService service)
    {
        Service = service;
    }

    /// <summary>
    /// Loads <c>Data/NeuralNets/{modus}/training_net.dat</c> on the CPU and starts its inference worker.
    /// </summary>
    /// <param name="modus">The game modus of the model.</param>
    /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
    /// <returns>The running service.</returns>
    public static async Task<RunningNeuralEvalService> StartAsync(GameModus modus, int maxBatchSize = BatchedNeuralEvalService.DefaultMaxBatchSize)
    {
        var modelPath = Path.Combine("Data", "NeuralNets", modus.ToString(), "training_net.dat");
        var service = TorchSharpEvalServiceFactory.Create(modus, modelPath, CPU, maxBatchSize);
        await service.StartAsync(CancellationToken.None);
        return new RunningNeuralEvalService(service);
    }

    // <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Service.StopAsync(CancellationToken.None);
        }
        finally
        {
            Service.Dispose();
        }
    }
}
