using GammonX.Engine.Models;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

namespace GammonX.Mars.NN.Tests.Stubs;

/// <summary>
/// Predicts the outcome of an after-state from the pip counts only, so analysis tests get deterministic and
/// explainable equities: the side with fewer pips wins more often, and there are no gammons.
/// </summary>
internal sealed class PipCountNeuralEvalService : INeuralEvalService
{
    // pips of difference that change the odds by a factor of e
    private const double PipScale = 15d;

    // <inheritdoc />
    public int MaxBatchSize => 32;

    // <inheritdoc />
    public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite)
    {
        return ExtractFeatures(model, board, isWhite, null);
    }

    // <inheritdoc />
    public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination)
    {
        var features = destination ?? new float[2];
        features[0] = isWhite ? board.PipCountWhite : board.PipCountBlack;
        features[1] = isWhite ? board.PipCountBlack : board.PipCountWhite;
        return features;
    }

    // <inheritdoc />
    public Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
    {
        var predictions = features.Select(Predict).ToArray();
        return Task.FromResult(predictions);
    }

    // <inheritdoc />
    public Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken)
    {
        var features = ExtractFeatures(model, board, isWhite);
        return Task.FromResult(Predict(features));
    }

    /// <summary>
    /// Calculates the win probability of the side whose pips are <paramref name="ownPips"/>.
    /// </summary>
    public static double WinProbability(double ownPips, double opponentPips)
    {
        return 1d / (1d + Math.Exp((ownPips - opponentPips) / PipScale));
    }

    private static float[] Predict(float[] features)
    {
        var win = (float)WinProbability(features[0], features[1]);
        return [win, 0f, 0f, 0f, 0f];
    }
}
