using GammonX.Engine.Extensions;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.TorchSharp.Services;
using GammonX.Mars.NN.TorchSharp.Tests.Data;
using GammonX.Mars.NN.TorchSharp.Tests.Utils;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Newtonsoft.Json;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Services;

public class DefaultFeatureEvalServiceTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(1, 3)]
    [InlineData(1, 4)]
    [InlineData(1, 5)]
    [InlineData(1, 6)]
    [InlineData(2, 2)]
    [InlineData(2, 3)]
    [InlineData(2, 4)]
    [InlineData(2, 5)]
    [InlineData(2, 6)]
    [InlineData(3, 3)]
    [InlineData(3, 4)]
    [InlineData(3, 5)]
    [InlineData(3, 6)]
    [InlineData(4, 4)]
    [InlineData(4, 5)]
    [InlineData(4, 6)]
    [InlineData(5, 5)]
    [InlineData(5, 6)]
    [InlineData(6, 6)]
    public async Task CanEvalTwoPlyBackgammonStartBoard(int roll1, int roll2)
    {
        var modus = GameModus.Backgammon;
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        var boardContract = board.ToContract(false);
        Assert.NotNull(boardContract);

        var modelPath = Path.Combine("Data/NeuralNets", $"{modus}", "training_net.dat");
        var device = cuda.is_available() ? CUDA : CPU;
        var nnEvalService = TorchSharpEvalServiceFactory.Create(modus, modelPath, device);
        var cancellationTokenSource = new CancellationTokenSource();
        await nnEvalService.StartAsync(cancellationTokenSource.Token);
        var evalService = FeatureEvalServiceFactory.Create(modus, nnEvalService);
        Assert.NotNull(evalService);

        var contactWeights = EvalWeights.GetContactWeights(modus);
        contactWeights.Validate();

        var requestWhite = new EvalMoveRequestContract
        {
            TurnNumber = 0,
            Board = boardContract,
            Modus = modus,
            Rolls = [roll1, roll2],
            IsWhite = true,
            BotLevel = BotLevel.Expert
        };
        var resultWhite = await evalService.EvalMoveSequencesAsync(new FeatureEvalOptions
        {
            EvalMoveRequest = requestWhite,
            ContactWeights = contactWeights,
            TurnNumber = requestWhite.TurnNumber,
        }, TestContext.Current.CancellationToken);
        Assert.NotNull(resultWhite);

        await cancellationTokenSource.CancelAsync();
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    public async Task BotMustAcceptDouble(GameModus modus)
    {
        await using var nnEvalService = await RunningNeuralEvalService.StartAsync(modus);
        var evalService = FeatureEvalServiceFactory.Create(modus, nnEvalService.Service);

        var evalCubeReq = JsonConvert.DeserializeObject<EvalCubeRequestContract>(MockRequests.CubeEvalRequestMustOfferDouble);
        Assert.NotNull(evalCubeReq);

        var cubeEval = await evalService.EvalCubeAsync(new FeatureEvalOptions
        {
            EvalCubeRequest = evalCubeReq,
            IsWhite = evalCubeReq.IsWhite,
            TurnNumber = evalCubeReq.TurnNumber,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(CubeAction.NoDouble, cubeEval.ShouldOffer);
        Assert.Equal(CubeAction.Take, cubeEval.ShouldTake);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    public async Task BotOffersInstantDoubleIfBehindBig(GameModus modus)
    {
        await using var nnEvalService = await RunningNeuralEvalService.StartAsync(modus);
        var evalService = FeatureEvalServiceFactory.Create(modus, nnEvalService.Service);

        var evalCubeReq = JsonConvert.DeserializeObject<EvalCubeRequestContract>(MockRequests.CubeEvalRequestOnePlayerIsBehindBig);
        Assert.NotNull(evalCubeReq);

        var cubeEval = await evalService.EvalCubeAsync(new FeatureEvalOptions
        {
            EvalCubeRequest = evalCubeReq,
            IsWhite = evalCubeReq.IsWhite,
            TurnNumber = evalCubeReq.TurnNumber,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(CubeAction.Double, cubeEval.ShouldOffer);
        Assert.Equal(CubeAction.Take, cubeEval.ShouldTake);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    public async Task BotAcceptsEarlyDouble(GameModus modus)
    {
        await using var nnEvalService = await RunningNeuralEvalService.StartAsync(modus);
        var evalService = FeatureEvalServiceFactory.Create(modus, nnEvalService.Service);

        var evalCubeReq = JsonConvert.DeserializeObject<EvalCubeRequestContract>(MockRequests.CubeEvaleRequestBotOffersEarlyDouble);
        Assert.NotNull(evalCubeReq);

        var cubeEval = await evalService.EvalCubeAsync(new FeatureEvalOptions
        {
            EvalCubeRequest = evalCubeReq,
            IsWhite = evalCubeReq.IsWhite,
            TurnNumber = evalCubeReq.TurnNumber,
        }, TestContext.Current.CancellationToken);
        // on roll the bot is only slightly ahead at 7-away/7-away; a cubeless model would double here, but a double
        // hands the cube to the opponent, so the cube efficiency keeps no double ahead of double/take
        Assert.Equal(CubeAction.NoDouble, cubeEval.ShouldOffer);
        Assert.True(cubeEval.NoDouble > cubeEval.DoubleTake);
        // with the opponent on roll the bot is only slightly behind, so it takes an early double
        Assert.Equal(CubeAction.Take, cubeEval.ShouldTake);
        Assert.True(cubeEval.Take > cubeEval.Pass);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    public async Task BotMustTakeInstantDoubleIfOppBehindBig(GameModus modus)
    {
        await using var nnEvalService = await RunningNeuralEvalService.StartAsync(modus);
        var evalService = FeatureEvalServiceFactory.Create(modus, nnEvalService.Service);

        var evalCubeReq = JsonConvert.DeserializeObject<EvalCubeRequestContract>(MockRequests.CubeEvalRequestBotMustTakeInstantDoubleIfOppBehindBig);
        Assert.NotNull(evalCubeReq);

        var cubeEval = await evalService.EvalCubeAsync(new FeatureEvalOptions
        {
            EvalCubeRequest = evalCubeReq,
            IsWhite = evalCubeReq.IsWhite,
            TurnNumber = evalCubeReq.TurnNumber,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(CubeAction.NoDouble, cubeEval.ShouldOffer);
        Assert.Equal(CubeAction.Take, cubeEval.ShouldTake);
    }
}
