using System.Diagnostics.Metrics;

using GammonX.Diagnostics.Engine;
using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Tests.Services;

public class MoveGenerationCancellationTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Plakoto)]
    [InlineData(GameModus.Fevga)]
    public void CancellationDuringDoublesTraversalRestoresBoardAndHistory(GameModus modus)
    {
        var service = BoardServiceFactory.Create(modus);
        var board = CreateBoardWithTranspositions(service, modus);
        int[] rolls = [2, 2, 2, 2];
        service.AddRollEventToHistory(board, true, rolls);
        var original = board.DeepClone();
        var history = board.History.Events.ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cancelledDuringTraversal = false;
        var traversalThread = Environment.CurrentManagedThreadId;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EvaluationMetrics.MeterName && instrument.Name == EvaluationMetrics.ReusedStateCountName)
                meterListener.EnableMeasurementEvents(instrument);
        };
        // a reused doubles state is reported while moves are applied, so the board differs from the original
        listener.SetMeasurementEventCallback<long>((_, _, _, _) =>
        {
            var midTraversal = Environment.CurrentManagedThreadId == traversalThread && !board.Equals(original);
            if (midTraversal)
            {
                cancelledDuringTraversal = true;
                cancellation.Cancel();
            }
        });
        listener.Start();

        Assert.ThrowsAny<OperationCanceledException>(() => service.GetUniqueLegalMoveSequences(board, true, rolls, cancellation.Token));

        Assert.True(cancelledDuringTraversal);
        Assert.True(board.Equals(original));
        Assert.Equal(history, board.History.Events.ToArray());
        Assert.Equal(new[] { 2, 2, 2, 2 }, rolls);
        listener.Dispose();
        Assert.NotEmpty(service.GetUniqueLegalMoveSequences(board, true, rolls, TestContext.Current.CancellationToken));
    }

    private static IBoardModel CreateBoardWithTranspositions(IBoardService service, GameModus modus)
    {
        if (modus != GameModus.Fevga)
        {
            return service.CreateBoard();
        }

        // until the first Fevga checker passed the opponent's start, only that checker moves and no position repeats
        var fields = new int[24];
        fields[0] = -3;
        fields[12] = 1;
        var contract = new BoardModelContract { Fields = fields, HomeBarCountWhite = 12, HomeBarCountBlack = 14 };
        return service.CreateBoard(contract);
    }
}
