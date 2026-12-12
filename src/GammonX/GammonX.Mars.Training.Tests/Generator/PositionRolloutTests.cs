using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN;
using GammonX.Mars.Training.Generator;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.Training.Tests.Generator;

public sealed class PositionRolloutTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnePointBearoffAlwaysLosesForOriginalMover(bool nextIsWhite)
    {
        var board = Bearoff(nextIsWhite, 1);
        var model = new SelfPlayEntry(null, BotLevel.Hard);
        var weights = EvalWeights.GetContactWeights(board.Modus);

        var counts = await PositionRollout.RunAsync(board, nextIsWhite, 36, model, weights, 14, 8,
            TestContext.Current.CancellationToken);

        Assert.Equal(8, counts.Completed);
        Assert.Equal(0, counts.Unfinished);
        Assert.Equal(8, counts.GetCount(GameResult.LostSingle));
        Assert.Equal(new float[5], counts.GetLabels());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FourPointBearoffWinsExactlyTwiceForOriginalMover(bool nextIsWhite)
    {
        var board = Bearoff(nextIsWhite, 4);
        var model = new SelfPlayEntry(null, BotLevel.Hard);
        var weights = EvalWeights.GetContactWeights(board.Modus);
        var counts = new RolloutCounts();
        for (int first = 1; first <= 6; first++)
        {
            for (int second = 1; second <= 6; second++)
            {
                var dice = new Mock<IDiceService>();
                dice.SetupSequence(d => d.Roll(2, 6))
                    .Returns(new[] { first, second })
                    .Returns(new[] { 1, 1 });
                var trial = await SelfPlayRunner.RunContinuationAsync(board, nextIsWhite, 36, dice.Object, model, weights);
                var expected = first + second == 3 ? GameResult.Single : GameResult.LostSingle;
                Assert.Equal(expected, trial.MoverResult);
                counts.Record(trial.MoverResult);
            }
        }

        Assert.Equal(36, counts.Completed);
        Assert.Equal(2, counts.GetCount(GameResult.Single));
        Assert.Equal(new[] { 2f / 36, 0f, 0f, 0f, 0f }, counts.GetLabels());
    }

    [Fact]
    public void AllSixOutcomesUseCumulativeHeadsAndCompletedDenominator()
    {
        var counts = new RolloutCounts();
        counts.Record(GameResult.Unknown);
        Assert.Throws<InvalidOperationException>(() => counts.GetLabels());

        GameResult[] outcomes = [GameResult.Single, GameResult.Gammon, GameResult.Backgammon,
            GameResult.LostSingle, GameResult.LostGammon, GameResult.LostBackgammon];
        foreach (var outcome in outcomes)
        {
            counts.Record(outcome);
        }

        Assert.Equal(6, counts.Completed);
        Assert.Equal(1, counts.Unfinished);
        Assert.Equal(new[] { 3f / 6, 2f / 6, 1f / 6, 2f / 6, 1f / 6 }, counts.GetLabels());
    }

    [Fact]
    public void TrialStreamsAreStableAndIndependentOfExecutionOrder()
    {
        const string opening = "4HPwATDgc/ABMA";
        var dice = new RolloutDice(14, opening, 0);
        var first = dice.Roll(8, 6);
        var second = dice.Roll(8, 6);
        Assert.Equal(new[] { 5, 1, 1, 1, 3, 6, 4, 1 }, first);
        var replay = new RolloutDice(14, opening, 0);
        Assert.Equal(first.Concat(second), replay.Roll(16, 6));
        Assert.NotEqual(first, new RolloutDice(15, opening, 0).Roll(8, 6));
        Assert.NotEqual(first, new RolloutDice(14, opening, 1).Roll(8, 6));
        Assert.NotEqual(first, new RolloutDice(14, "4HPhASjgc/ABMA", 0).Roll(8, 6));
    }

    private static IBoardModel Bearoff(bool nextIsWhite, int nextPlayerPoint)
    {
        var contract = new BoardModelContract
        {
            Fields = new int[24],
            BearOffCountWhite = 14,
            BearOffCountBlack = 14
        };
        contract.Fields[nextIsWhite ? 24 - nextPlayerPoint : 23] = -1;
        contract.Fields[nextIsWhite ? 0 : nextPlayerPoint - 1] = 1;
        return BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(contract);
    }
}
