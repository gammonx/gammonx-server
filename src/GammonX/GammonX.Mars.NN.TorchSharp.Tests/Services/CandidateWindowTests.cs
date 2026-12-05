using GammonX.Engine.Services;

using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Services;

[Collection(nameof(PerformanceTestCollection))]
public class CandidateWindowTests
{
    [Fact]
    public async Task ActualWorkerShutdownFinishesEveryProducer()
    {
        using var neural = TorchSharpEvalServiceFactory.Create(
            GameModus.Backgammon, Path.Combine("Data", "NeuralNets", "Backgammon", "training_net.dat"),
            CPU);

        await neural.StartAsync(CancellationToken.None);

        try
        {
            var boards = BoardServiceFactory.Create(GameModus.Backgammon);
            var board = boards.CreateBoard();
            var original = board.DeepClone();
            var moves = boards.GetUniqueLegalMoveSequences(board, true, [2, 3], TestContext.Current.CancellationToken);
            var service = new DefaultFeatureEvalService(neural, GameModus.Backgammon) { ParallelCandidateCount = 4 };
            var options = new FeatureEvalOptions
            {
                Candidates = moves,
                IsWhite = true,
                TurnNumber = 1,
                ContactWeights = EvalWeights.DefaultContactWeights,
                BotLevel = BotLevel.Expert,
            };
            var evaluation = service.GetCandidatesByEvalAsync(options, board, TestContext.Current.CancellationToken);
            await neural.StopAsync(CancellationToken.None);
            var error = await Record.ExceptionAsync(() => evaluation.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            Assert.NotNull(error);
            Assert.IsNotType<TimeoutException>(error);
            Assert.True(board.Equals(original));
            await Assert.ThrowsAsync<InvalidOperationException>(() => neural.PredictBatchAsync([new float[216]], TestContext.Current.CancellationToken));
        }
        finally
        {
            await neural.StopAsync(CancellationToken.None);
        }
    }
}
