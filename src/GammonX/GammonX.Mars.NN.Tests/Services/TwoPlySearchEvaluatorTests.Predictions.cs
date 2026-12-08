using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

namespace GammonX.Mars.NN.Tests.Services;

public partial class TwoPlySearchEvaluatorTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(32)]
    public async Task ReturnsDiceWeightedPredictionsOfTheBestEquityReply(int cap)
    {
        var harness = CreateHarness(rolls => rolls.Length == 4
            ? [CreateSequence(3), CreateSequence(1), CreateSequence(2)]
            : [CreateSequence(3), CreateSequence(1)]);
        float[][] predictions =
        [
            [0.8f, 0.1f, 0.02f, 0.1f, 0.02f],
            [0.6f, 0.55f, 0.2f, 0.05f, 0.01f],
            [0.4f, 0.2f, 0.05f, 0.3f, 0.1f]
        ];
        var originals = predictions.Select(row => row.ToArray()).ToArray();
        var result = await EvaluatePredictions(harness, cap, marker =>
            new EvalResult(GameEquityModel.CalculateEquity(predictions[marker - 1]), predictions[marker - 1]));

        Assert.NotNull(result.Prediction);
        // Six doubles select reply 2 despite its lower pWin; thirty other rolls select reply 1.
        float[] expected = [0.23333333f, 0.09166667f, 0.01833333f, 0.175f, 0.05f];
        Assert.Equal(5, result.Prediction.Length);
        for (var head = 0; head < expected.Length; head++)
            Assert.Equal(expected[head], result.Prediction[head], 6);
        Assert.Equal(-0.64833333d, result.Equity, 6);
        Assert.Equal(result.Equity, GameEquityModel.CalculateEquity(result.Prediction), 6);
        for (var row = 0; row < predictions.Length; row++)
            Assert.Equal(originals[row], predictions[row]);
    }

    [Fact]
    public async Task PreservesFirstReplyPredictionsWhenEquitiesTie()
    {
        var harness = CreateHarness(_ => [CreateSequence(1), CreateSequence(2)]);
        var result = await EvaluatePredictions(harness, 1, marker =>
            new EvalResult(0.25d, marker == 1
                ? [0.625f, 0.125f, 0f, 0.125f, 0f]
                : [0.5f, 0.25f, 0f, 0f, 0f]));

        Assert.Equal(-0.25d, result.Equity, 12);
        Assert.Equal(new[] { 0.375f, 0.125f, 0f, 0.125f, 0f }, result.Prediction);
    }

    [Fact]
    public async Task DoesNotInventPredictionsWhenASelectedRollHasNone()
    {
        var harness = CreateHarness(rolls => [CreateSequence(rolls.Length == 4 ? 1 : 2)]);
        var result = await EvaluatePredictions(harness, 4, marker => marker == 1
            ? new EvalResult(1d, null)
            : new EvalResult(0d, [0.5f, 0f, 0f, 0f, 0f]));

        Assert.Equal(-1d / 6d, result.Equity, 12);
        Assert.Null(result.Prediction);
    }

    [Fact]
    public async Task SupportsOneHeadPredictionsMixedWithExactTerminalReplies()
    {
        var harness = CreateHarness(rolls => [CreateSequence(rolls.Length == 4 ? 1 : 2)]);
        var result = await EvaluatePredictions(harness, 4, marker => marker == 1
            ? new EvalResult(1d, [1f, 0f, 0f, 0f, 0f])
            : new EvalResult(0.6d, [0.6f]));

        Assert.Equal(-2d / 3d, result.Equity, 12);
        Assert.NotNull(result.Prediction);
        Assert.Equal(5, result.Prediction.Length);
        Assert.Equal(1f / 3f, result.Prediction[0], 6);
        Assert.All(result.Prediction.Skip(1), value => Assert.Equal(0f, value));
    }

    [Fact]
    public async Task InvertsGammonHeadsAndKeepsTerminalGammonReplies()
    {
        var harness = CreateHarness(rolls => [CreateSequence(rolls.Length == 4 ? 1 : 2)]);
        var result = await EvaluatePredictions(harness, 4, marker => marker == 1
            ? new EvalResult(2d, [1f, 1f, 0f, 0f, 0f])
            : new EvalResult(0.125d, [0.5f, 0.25f, 0f, 0.125f, 0f]));

        Assert.Equal(-7d / 16d, result.Equity, 12);
        Assert.NotNull(result.Prediction);
        float[] expected = [5f / 12f, 5f / 48f, 0f, 3f / 8f, 0f];
        for (var head = 0; head < expected.Length; head++)
            Assert.Equal(expected[head], result.Prediction[head], 6);
    }

    [Fact]
    public async Task RepeatedPositionsKeepTheTieOrderOfEachRoll()
    {
        // doubles reach the two positions in reverse order; equal equities keep the first reply of each roll
        var harness = CreateHarness(rolls => rolls.Length == 4
            ? [CreateSequence(2), CreateSequence(1)]
            : [CreateSequence(1), CreateSequence(2)]);
        var scored = 0;
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, CloneBoard);

        var result = await evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, _) => new PreparedPosition([board.Fields[0]]),
            positions =>
            {
                scored += positions.Count;
                return Task.FromResult(positions.Select(position => new EvalResult(0.25d, position.Features![0] == 1
                    ? [0.625f, 0.125f, 0f, 0.125f, 0f]
                    : [0.5f, 0.25f, 0f, 0f, 0f])).ToArray());
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, scored);
        Assert.Equal(-0.25d, result.Equity, 12);
        // thirty non-double rolls keep reply 1, six doubles keep reply 2 (inverted to the player's perspective)
        float[] expected = [0.39583333f, 0.10416667f, 0f, 0.14583333f, 0f];
        Assert.NotNull(result.Prediction);
        for (var head = 0; head < expected.Length; head++)
            Assert.Equal(expected[head], result.Prediction[head], 6);
    }

    private static Task<EvalResult> EvaluatePredictions(
        Harness harness, int cap, Func<int, EvalResult> evaluate)
    {
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, CloneBoard, cap);
        return evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, _) => new PreparedPosition([board.Fields[0]]),
            positions => Task.FromResult(positions.Select(position => evaluate((int)position.Features![0])).ToArray()),
            TestContext.Current.CancellationToken);
    }
}
