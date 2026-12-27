using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.Training.Gen15;
using GammonX.Mars.Training.Generator;
using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.Training.Tests.Gen15;

public sealed class ObserverTests
{
    [Fact]
    public void ComparesTheOriginalWinnerEvenWhenItFallsToThird()
    {
        Candidate[] rows = [Row("C", -1), Row("B", 0.3), Row("A", 0.4)];
        Assert.Equal(2, DecisionObserver.Best(rows, 1e-6));
        Assert.Equal(1, DecisionObserver.Best(rows.AsSpan(0, 2), 1e-6));
        rows[1] = Row("B", 0.4);
        Assert.Equal(2, DecisionObserver.Best(rows, 1e-6));
        rows[0] = Row("C", 0.3999999);
        Assert.Equal(0, DecisionObserver.Best(rows, 1e-6));

        static Candidate Row(string id, double score)
        {
            return new Candidate(id, [], false, [], 1, 0, [], 1, score, []);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuditKeepsThePlayedSequenceAndBothPerspectives(bool starts)
    {
        var net = new Mock<INeuralEvalService>();
        net.SetupGet(n => n.MaxBatchSize).Returns(128);
        net.Setup(n => n.ExtractFeatures(It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>()))
            .Returns(() => new float[216]);
        net.Setup(n => n.ExtractFeatures(It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>(), It.IsAny<float[]>()))
            .Returns(() => new float[216]);
        net.Setup(n => n.PredictBatchAsync(It.IsAny<float[][]>(), It.IsAny<CancellationToken>()))
            .Returns((float[][] batch, CancellationToken _) => Task.FromResult(
                batch.Select(_ => new float[] { 0.6f, 0.2f, 0, 0.1f, 0 }).ToArray()));
        var model = new SelfPlayEntry(net.Object, BotLevel.Hard);
        var search = new Search(0, 2, 0.05, [0], [2], 0.9, 1e-6, 0.015, 0.05);
        var decisions = new List<Decision>();
        var observer = new DecisionObserver(0, net.Object, search, turn => turn <= 2 ? 0 : 1, decisions.Add);
        var plain = new List<string>();
        var mined = new List<string>();
        var opening = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
        var id = PositionId.Encode(opening, true);
        var token = TestContext.Current.CancellationToken;

        await SelfPlayRunner.PlayCaptureGameAsync(model, new RolloutDice(12, id, 0), starts,
            (b, w, _) => plain.Add(PositionId.Encode(b, !w)), cancellationToken: token);
        await SelfPlayRunner.PlayCaptureGameAsync(model, new RolloutDice(12, id, 0), starts,
            (b, w, _) => mined.Add(PositionId.Encode(b, !w)), observer, token);

        Assert.Equal(plain, mined);
        Assert.Equal(starts, decisions[0].White);
        Assert.Equal("audit", decisions[0].Reason);
        Assert.Equal(decisions[0].Legal, decisions[0].Candidates.Length);
        Assert.Equal(mined[0], decisions[0].Candidates[0].Id);
        Assert.Equal(0.4f, decisions[0].Candidates[0].Target[0], 5);
    }
}
