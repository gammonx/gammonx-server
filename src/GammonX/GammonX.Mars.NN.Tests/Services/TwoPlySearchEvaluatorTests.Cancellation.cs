using GammonX.Engine.Models;
using GammonX.Mars.NN.Services;

namespace GammonX.Mars.NN.Tests.Services;

public partial class TwoPlySearchEvaluatorTests
{
    [Fact]
    public async Task CancellationAfterScoringRestoresTheWorkingBoardAndStopsBeforeTheNextRoll()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var harness = CreateHarness(_ => [CreateSequence(1), CreateSequence(2)]);
        var clones = new List<IBoardModel>();
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object,
            board =>
            {
                var clone = CloneBoard(board);
                clones.Add(clone);
                return clone;
            }, maxBatchSize: 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, _) => new PreparedPosition([board.Fields[0]]), positions =>
            {
                cancellation.Cancel();
                return Task.FromResult(new EvalResult[positions.Count]);
            }, cancellation.Token));

        Assert.Single(harness.RequestedRolls);
        Assert.Equal(0, harness.Fields[0]);
        Assert.NotEmpty(clones);
        Assert.All(clones, board => Assert.Equal(0, board.Fields[0]));
    }
}
