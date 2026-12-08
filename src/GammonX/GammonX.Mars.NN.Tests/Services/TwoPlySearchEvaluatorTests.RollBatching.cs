using GammonX.Mars.NN.Services;

namespace GammonX.Mars.NN.Tests.Services;

public partial class TwoPlySearchEvaluatorTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(32)]
    [InlineData(64)]
    public async Task PacksRollsAndPassesWithoutChangingRowOrderOrWeightedMaxima(int cap)
    {
        var expectedRows = new List<int>();
        var expectedScore = 0d;
        for (var first = 1; first <= 6; first++)
        {
            for (var second = first; second <= 6; second++)
            {
                var key = first * 10 + second;
                var rows = Markers(key);
                expectedRows.AddRange(rows);
                expectedScore -= (first == second ? 1d : 2d) * rows.Max() / 36d;
            }
        }

        var harness = CreateHarness(rolls =>
        {
            var key = rolls[0] * 10 + rolls[1];
            return key % 3 == 0 ? [] : Markers(key).Select(marker => CreateSequence(marker)).ToArray();
        }, initialMarker: 7);
        var actualRows = new List<int>();
        var sizes = new List<int>();
        var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, CloneBoard, cap);

        var score = await evaluator.EvaluateAsync(harness.Board.Object, true,
            (board, white) =>
            {
                Assert.False(white);
                return new PreparedPosition([board.Fields[0]]);
            },
            async positions =>
            {
                await Task.Yield();
                var markers = positions.Select(position => (int)position.Features![0]).ToArray();
                sizes.Add(markers.Length);
                actualRows.AddRange(markers);
                return markers.Select(marker => new EvalResult(marker, null)).ToArray();
            },
            TestContext.Current.CancellationToken);

        // the passing rolls share the root position, which is a row once at its first occurrence
        var distinctRows = expectedRows.Distinct().ToList();
        Assert.Equal(distinctRows, actualRows);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expectedScore), BitConverter.DoubleToInt64Bits(score.Equity));
        Assert.Equal((distinctRows.Count + cap - 1) / cap, sizes.Count);
        Assert.All(sizes.SkipLast(1), size => Assert.Equal(cap, size));
        Assert.InRange(sizes[^1], 1, cap);
        Assert.Equal(21, harness.RequestedRolls.Count);
        Assert.Equal(7, harness.Fields[0]);

        static int[] Markers(int key) => key % 3 == 0
            ? [7]
            : Enumerable.Range(0, 35 + key % 11).Select(index => key * 100 + index).ToArray();
    }
}
