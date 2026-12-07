using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Generator;

/// <summary>
/// Simulates repeatable cubeless trials from a standard backgammon afterstate.
/// </summary>
public static class PositionRollout
{
    /// <summary>
    /// Runs independently seeded Mars continuations for one position.
    /// </summary>
    /// <param name="board">Original mover's afterstate.</param>
    /// <param name="nextIsWhite">Color on roll.</param>
    /// <param name="completedTurns">Absolute turn number of the afterstate.</param>
    /// <param name="model">Fixed evaluator and search level for both players.</param>
    /// <param name="contactWeights">Mars weights used for move ranking.</param>
    /// <param name="pilotSeed">Shared pilot seed. Each zero-based trial index and Position ID determines its own dice stream.</param>
    /// <param name="trialCount">Number of trials to attempt.</param>
    /// <param name="cancellationToken">Checked between games.</param>
    /// <returns>Exclusive outcome counts from the original mover's perspective, including unfinished trials.</returns>
    public static async Task<RolloutCounts> RunAsync(IBoardModel board, bool nextIsWhite, int completedTurns,
        SelfPlayEntry model, ContactWeightModel contactWeights, int pilotSeed, int trialCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(trialCount);
        var positionId = PositionId.Encode(board, nextIsWhite);
        var counts = new RolloutCounts();
        for (int trial = 0; trial < trialCount; trial++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dice = new RolloutDice(pilotSeed, positionId, trial);

            var result = await SelfPlayRunner.RunContinuationAsync(
                board, 
                nextIsWhite, 
                completedTurns,
                dice, model, contactWeights);

            counts.Record(result.MoverResult);
        }
        
        return counts;
    }
}

/// <summary>
/// Counts mutually exclusive cubeless outcomes and builds cumulative Default training labels.
/// </summary>
public sealed class RolloutCounts
{
    private readonly Dictionary<GameResult, int> _counts = new();

    /// <summary>Gets the number of trials with a terminal checker-play result.</summary>
    public int Completed { get; private set; }

    /// <summary>Gets the number of turn-limit exits.</summary>
    public int Unfinished { get; private set; }

    /// <summary>Looks up the number of completed trials with a particular outcome.</summary>
    /// <param name="outcome">Single, gammon or backgammon win or loss from the original mover's perspective.</param>
    /// <returns>The exclusive outcome count.</returns>
    public int GetCount(GameResult outcome)
    {
        return _counts.GetValueOrDefault(outcome);
    }

    internal void Record(GameResult outcome)
    {
        if (outcome == GameResult.Unknown)
        {
            Unfinished++;
            return;
        }

        if (outcome is not (GameResult.Single or GameResult.Gammon or GameResult.Backgammon or
            GameResult.LostSingle or GameResult.LostGammon or GameResult.LostBackgammon))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Expected a cubeless backgammon outcome.");
        }

        _counts[outcome] = GetCount(outcome) + 1;
        Completed++;
    }

    /// <summary>Computes the five cumulative Default labels from completed trials.</summary>
    /// <returns>Win, gammon win, backgammon win, gammon loss and backgammon loss probabilities.</returns>
    /// <exception cref="InvalidOperationException">No trial has completed.</exception>
    public float[] GetLabels()
    {
        if (Completed == 0)
        {
            throw new InvalidOperationException("A rollout label requires at least one completed trial.");
        }

        var labels = new float[ForwardViewTdCalculator.FullHeadCount];
        foreach (var (outcome, count) in _counts)
        {
            var reward = ForwardViewTdCalculator.GetTerminalReward(outcome);
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] += count * reward[i];
            }
        }
        
        for (int i = 0; i < labels.Length; i++)
        {
            labels[i] /= Completed;
        }
        
        return labels;
    }
}
