using GammonX.Mars.NN.Nets;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Tests.Stubs;

/// <summary>
/// Runs a delegate instead of a neural network, so tests can control every forward pass.
/// </summary>
/// <param name="metadata">The metadata that defines the output width.</param>
/// <param name="featureCount">The number of input features per row.</param>
/// <param name="forward">Receives a copy of the input rows and the row count and returns the output values.</param>
internal sealed class FakeNetInferenceBackend(NetModelMetadata metadata, int featureCount, Func<float[], int, float[]> forward)
    : INetInferenceBackend
{
    private int _runs;

    /// <summary>
    /// Gets the number of forward passes that were started.
    /// </summary>
    public int Runs => Volatile.Read(ref _runs);

    /// <summary>
    /// Gets a value indicating whether the backend was disposed.
    /// </summary>
    public bool IsDisposed { get; private set; }

    // <inheritdoc />
    public NetModelMetadata Metadata => metadata;

    // <inheritdoc />
    public int FeatureCount => featureCount;

    /// <summary>
    /// Creates a backend whose output width is <paramref name="outputCount"/>.
    /// </summary>
    /// <param name="outputCount">One, three, or five output values per row.</param>
    /// <param name="featureCount">The number of input features per row.</param>
    /// <param name="forward">Receives a copy of the input rows and the row count and returns the output values.</param>
    /// <returns>The fake backend.</returns>
    public static FakeNetInferenceBackend WithOutputs(int outputCount, int featureCount, Func<float[], int, float[]> forward)
    {
        var metadata = outputCount switch
        {
            1 => new NetModelMetadata(2, GameModus.Fevga, GameOutcomeOutputMode.LegacyIndependentSigmoid, NetArchitecture.A),
            3 => new NetModelMetadata(2, GameModus.Fevga, GameOutcomeOutputMode.MonotonicCumulative, NetArchitecture.B),
            5 => new NetModelMetadata(2, GameModus.Backgammon, GameOutcomeOutputMode.LegacyIndependentSigmoid, NetArchitecture.A),
            _ => throw new ArgumentOutOfRangeException(nameof(outputCount))
        };

        return new FakeNetInferenceBackend(metadata, featureCount, forward);
    }

    // <inheritdoc />
    public void Run(ReadOnlySpan<float> input, int rowCount, Span<float> output)
    {
        Interlocked.Increment(ref _runs);
        var values = forward(input.ToArray(), rowCount);
        if (values.Length != output.Length)
        {
            throw new InvalidDataException("The fake network returned an unexpected number of values.");
        }

        values.CopyTo(output);
    }

    // <inheritdoc />
    public void Dispose()
    {
        IsDisposed = true;
    }
}
