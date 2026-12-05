using GammonX.Engine.Extensions;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Nets;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.NN.TorchSharp.Tests.Utils;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Services;

[Collection(nameof(PerformanceTestCollection))]
public class BatchEvaluationTests
{
    [Theory]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public async Task GammonModelsAgreeAcrossBatchSizes(GameModus modus)
    {
        var model = NetModelFactory.CreateNew(modus, CPU,
            GameOutcomeOutputMode.MonotonicCumulative, NetArchitecture.B);
        var extractor = FeatureVectorExtractorFactory.Create(modus);
        using var batched = new BatchedNeuralEvalService(new TorchSharpInferenceBackend(model, CPU), extractor, 4);
        await batched.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            foreach (var count in new[] { 1, 4, 2 })
            {
                var rows = Enumerable.Range(0, count).Select(i => Enumerable.Repeat(i / 10f, extractor.FeatureCount).ToArray()).ToArray();
                var expected = new float[count][];
                for (var row = 0; row < count; row++)
                    expected[row] = (await batched.PredictBatchAsync([rows[row]], TestContext.Current.CancellationToken))[0];
                var actual = await batched.PredictBatchAsync(rows, TestContext.Current.CancellationToken);
                for (var row = 0; row < count; row++)
                {
                    Assert.Equal(5, actual[row].Length);
                    Assert.Equal(0f, actual[row][2]);
                    Assert.Equal(0f, actual[row][4]);
                    Assert.True(GameOutcomeConstraintValidator.Validate(actual[row]).IsValid);
                    for (var head = 0; head < 5; head++)
                        Assert.Equal(expected[row][head], actual[row][head], 6);
                }
            }
        }
        finally
        {
            await batched.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public async Task RealModelsImplementTheBatchContract(GameModus modus)
    {
        await using var running = await RunningNeuralEvalService.StartAsync(modus);
        var neural = running.Service;
        var eval = FeatureEvalServiceFactory.Create(modus, neural);
        var boardService = BoardServiceFactory.Create(modus);
        var rows = new List<float[]>();
        var expected = new List<float[]>();
        for (var turn = 0; turn < 3; turn++)
        {
            var board = boardService.CreateBoard();
            for (var history = 0; history < turn; history++)
                boardService.AddRollEventToHistory(board, true, [2, 3]);
            var model = eval.EvalPositionForTraining(new FeatureEvalOptions
            {
                BoardContract = board.ToContract(false),
                IsWhite = true,
                TurnNumber = turn,
            });
            rows.Add(neural.ExtractFeatures(model, board, true));
            var destination = Enumerable.Repeat(float.NaN, rows[^1].Length).ToArray();
            Assert.Same(destination, neural.ExtractFeatures(model, board, true, destination));
            Assert.Equal(rows[^1], destination);
            expected.Add(await neural.PredictAsync(model, board, true, TestContext.Current.CancellationToken));
        }

        var predictions = await neural.PredictBatchAsync(rows.ToArray(), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Count, predictions.Length);
        for (var row = 0; row < predictions.Length; row++)
        {
            Assert.Equal(5, predictions[row].Length);
            for (var head = 0; head < 5; head++)
                Assert.InRange(Math.Abs(predictions[row][head] - expected[row][head]), 0f, 1e-5f);
        }
        await Assert.ThrowsAsync<ArgumentException>(() => neural.PredictBatchAsync([], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => neural.PredictBatchAsync(new float[neural.MaxBatchSize + 1][], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => neural.PredictBatchAsync([[]], TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(GameModus.Backgammon, 32, true)]
    [InlineData(GameModus.Portes, 32, true)]
    [InlineData(GameModus.Tavla, 32, true)]
    [InlineData(GameModus.Fevga, 32, true)]
    [InlineData(GameModus.Plakoto, 32, true)]
    [InlineData(GameModus.Backgammon, 64, true)]
    [InlineData(GameModus.Portes, 64, true)]
    [InlineData(GameModus.Tavla, 64, true)]
    [InlineData(GameModus.Fevga, 64, true)]
    [InlineData(GameModus.Plakoto, 64, true)]
    [InlineData(GameModus.Backgammon, 32, false)]
    [InlineData(GameModus.Portes, 32, false)]
    [InlineData(GameModus.Tavla, 32, false)]
    [InlineData(GameModus.Fevga, 32, false)]
    [InlineData(GameModus.Plakoto, 32, false)]
    [InlineData(GameModus.Backgammon, 64, false)]
    [InlineData(GameModus.Portes, 64, false)]
    [InlineData(GameModus.Tavla, 64, false)]
    [InlineData(GameModus.Fevga, 64, false)]
    [InlineData(GameModus.Plakoto, 64, false)]
    public async Task RealModelsMatchSingleRowReferenceScoring(GameModus modus, int maxBatchSize, bool reuseReplyBoard)
    {
        var path = Path.Combine("Data", "NeuralNets", modus.ToString(), "training_net.dat");
        using var neural = TorchSharpEvalServiceFactory.Create(modus, path, CPU, maxBatchSize);
        await neural.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var service = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(
                FeatureEvalServiceFactory.Create(modus, neural));
            service.BatchAcrossRolls = true;
            service.ReuseReplyBoard = reuseReplyBoard;
            service.ReuseFeatureBuffers = true;
            var boardService = BoardServiceFactory.Create(modus);
            var board = boardService.CreateBoard();
            var request = new EvalBoardRequestContract
            {
                TurnNumber = 37,
                Board = board.ToContract(false),
                IsWhite = true,
                Modus = modus,
                BotLevel = BotLevel.Expert
            };
            var reference = await new TwoPlySearchEvaluator(boardService,
                async (positions, isWhite) =>
                {
                    var predictions = await neural.PredictAsync(
                        service.EvalPositionForTraining(new FeatureEvalOptions
                        {
                            BoardContract = positions[0].ToContract(false),
                            IsWhite = isWhite,
                            // The scored reply belongs to the opponent's next turn.
                            TurnNumber = request.TurnNumber + 1,
                        }), positions[0], isWhite, TestContext.Current.CancellationToken);
                    return new[] { new EvalResult(new GameEquityModel(new GameOutcomeModel(predictions)).Equity, predictions) };
                }, maxBatchSize: 1).EvaluateAsync(board, true, TestContext.Current.CancellationToken);
            var batched = await service.EvalBoardStateAsync(new FeatureEvalOptions
            {
                EvalBoardRequest = request,
                ContactWeights = EvalWeights.DefaultContactWeights,
                TurnNumber = request.TurnNumber,
            }, TestContext.Current.CancellationToken);
            Assert.True(double.IsFinite(reference.Equity));
            Assert.InRange(Math.Abs(reference.Equity - batched.Equity), 0d, 1e-5);
            Assert.NotNull(reference.Prediction);
            Assert.NotNull(batched.Prediction);
            Assert.Equal(reference.Prediction.Length, batched.Prediction.Length);
            for (var head = 0; head < reference.Prediction.Length; head++)
                Assert.InRange(Math.Abs(reference.Prediction[head] - batched.Prediction[head]), 0f, 1e-5f);
        }
        finally
        {
            await neural.StopAsync(CancellationToken.None);
        }
    }
}
