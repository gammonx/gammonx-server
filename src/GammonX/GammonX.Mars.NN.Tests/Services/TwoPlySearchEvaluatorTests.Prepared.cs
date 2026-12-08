using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Mars.NN.Services;
using Moq;

namespace GammonX.Mars.NN.Tests.Services;

public partial class TwoPlySearchEvaluatorTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(32)]
    public async Task PreparedRowsMatchAppliedRepliesAndUseOnlyOneWorkingBoard(int cap)
    {
        var harness = CreateHarness(rolls => rolls[0] == 3 ? [] :
            [CreateSequence(rolls[0], rolls[^1] + 10), CreateSequence(rolls[^1], rolls[0] + 20)], initialMarker: 7);
        var expectedRows = new List<double>();
        var expectedScore = 0d;
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++)
            {
                // a pass scores the unchanged root, otherwise each reply scores its last move target
                double[] replies = die1 == 3 ? [7] : [die2 + 10, die1 + 20];
                expectedRows.AddRange(replies);
                expectedScore -= (die1 == die2 ? 1d : 2d) * replies.Max() / 36d;
            }
        }
        var clones = new List<IBoardModel>();
        var rows = new List<double>();
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object,
            board => { var clone = CloneBoard(board); clones.Add(clone); return clone; }, cap);

        var score = await evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, white) =>
            {
                Assert.False(white);
                return new PreparedPosition([board.Fields[0]]);
            }, async positions =>
            {
                Assert.Equal(7, Assert.Single(clones).Fields[0]);
                Assert.InRange(positions.Count, 1, cap);
                await Task.Yield();
                var values = positions.Select(row => (double)row.Features![0]).ToArray();
                rows.AddRange(values);
                return values.Select(value => new EvalResult(value, null)).ToArray();
            }, TestContext.Current.CancellationToken);

        // different rolls reach the same reply position; each position is a row once, at its first occurrence
        Assert.Equal(expectedRows.Distinct(), rows);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expectedScore), BitConverter.DoubleToInt64Bits(score.Equity));
        Assert.Equal(7, Assert.Single(clones).Fields[0]);
        Assert.Equal(7, harness.Fields[0]);
    }

    [Fact]
    public async Task PreparedRowsRemainIndependentAndAdmissionStopsDuringAwait()
    {
        var harness = CreateHarness(rolls => [CreateSequence(RollKey(rolls) * 10 + 1), CreateSequence(RollKey(rolls) * 10 + 2)]);
        IBoardModel? working = null;
        var prepared = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, board => working = CloneBoard(board), 4);
        var evaluation = evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, _) => { prepared++; return new PreparedPosition([board.Fields[0]]); },
            async rows =>
            {
                await release.Task;
                Assert.Equal(0, working!.Fields[0]);
                var values = rows.Select(row => (double)row.Features![0]).ToArray();
                Assert.Equal(Enumerable.Range(0, rows.Count).Select(index => (double)(index % 2 + 1)), values.Select(value => value % 10));
                return values.Select(value => new EvalResult(value, null)).ToArray();
            }, TestContext.Current.CancellationToken);
        try
        {
            Assert.False(evaluation.IsCompleted);
            Assert.Equal(4, prepared);
            Assert.Equal(2, harness.RequestedRolls.Count);
            Assert.Equal(0, working!.Fields[0]);
        }
        finally
        {
            release.TrySetResult();
            await evaluation;
        }
        Assert.Equal(42, prepared);
    }

    [Theory]
    [InlineData("prepare")]
    [InlineData("generation")]
    [InlineData("move")]
    [InlineData("clone")]
    [InlineData("scorer")]
    [InlineData("count")]
    [InlineData("cancel")]
    public async Task PreparedPathRestoresBoardOnFailure(string failure)
    {
        var harness = CreateHarness(rolls =>
        {
            if (failure == "generation" && rolls[1] == 2)
                throw new InvalidDataException("generation");
            return [CreateSequence(1, 2)];
        });
        if (failure == "move")
            harness.BoardService.Setup(service => service.ApplyLegalMove(It.IsAny<IBoardModel>(), 1, 2, false, It.IsAny<MoveUndoLog>()))
                .Throws(new InvalidDataException("move before mutation"));
        IBoardModel? working = null;
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object,
            board => failure == "clone" ? throw new InvalidDataException("clone") : working = CloneBoard(board), 4);
        var error = await Record.ExceptionAsync(() => evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, _) => failure == "prepare" ? throw new InvalidDataException("prepare") : new PreparedPosition([board.Fields[0]]),
            async _ =>
            {
                await Task.Yield();
                Assert.Equal(0, working!.Fields[0]);
                if (failure == "scorer") throw new InvalidDataException("scorer");
                if (failure == "cancel") throw new OperationCanceledException(new CancellationToken(true));
                return [];
            }, TestContext.Current.CancellationToken));
        Assert.NotNull(error);
        if (failure == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsType<InvalidDataException>(error);
        if (working != null) Assert.Equal(0, working.Fields[0]);
        Assert.Equal(0, harness.Fields[0]);
    }
}
