using GammonX.Engine.History;
using GammonX.Engine.Models;

using GammonX.Mars.NN.Models;

namespace GammonX.Mars.NN.Tests.Data;

/// <summary>
/// Provides boards and model values for perspective symmetry tests.
/// </summary>
internal static class SymmetryTestData
{
    /// <summary>
    /// Creates a model whose player and opponent values all differ, so swapped perspectives are detectable.
    /// </summary>
    /// <returns>The asymmetric model.</returns>
    public static NormalizedEvalResultModel CreateAsymmetricModel()
    {
        return new NormalizedEvalResultModel
        {
            Race = false,
            PipDifference = 0.63,
            PipToBearOff = 0.21,
            PipToBearOffOpp = 0.79,
            MaxPrimeLengthPlayer = 0.13,
            MaxPrimeLengthOpp = 0.87,
            HomebarCountPlayer = 0.17,
            HomebarCountOpp = 0.83,
            BlotCount = 0.19,
            BlotCountOpp = 0.81,
            AnchorCountInFrontPlayer = 0.23,
            AnchorCountInFrontOpp = 0.77,
            AverageStackHeightPlayer = 0.29,
            AverageStackHeightOpp = 0.71,
            AverageDistanceToBearOffPlayer = 0.31,
            AverageDistanceToBearOffOpp = 0.69,
            AverageGapSizePlayer = 0.37,
            AverageGapSizeOpp = 0.63,
            CheckersInPrimeZonePlayer = 0.41,
            CheckersInPrimeZoneOpp = 0.59,
            PinCountPlayer = 0.43,
            PinCountOpp = 0.57,
            OppMotherPinned = 0.47,
            PlayerMotherPinned = 0.53,
            MotherDistancePlayer = 0.11,
            MotherDistanceOpp = 0.89,
            NumChFrontLastPin = 0.07,
            NumChFrontLastPinOpp = 0.93,
            BlotInStartRangeCount = 0.05,
            BlotInStartRangeCountOpp = 0.95,
        };
    }

    /// <summary>
    /// Appends alternating roll events to the board history.
    /// </summary>
    /// <param name="board">The board whose history is extended.</param>
    /// <param name="count">The number of roll events to add.</param>
    public static void AddRollHistory(IBoardModel board, int count)
    {
        var history = (IEditableBoardHistory)board.History;
        for (var i = 0; i < count; i++)
            history.Add(HistoryEventFactory.CreateRollEvent(i % 2 == 0, 1, 2));
    }
}
