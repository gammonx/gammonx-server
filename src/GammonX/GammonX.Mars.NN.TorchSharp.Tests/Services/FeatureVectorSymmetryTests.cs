using GammonX.Engine.Services;

using GammonX.Mars.NN.Nets;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;
using GammonX.Mars.NN.TorchSharp.Nets;

using GammonX.Models.Enums;

using static TorchSharp.torch;

namespace GammonX.Mars.NN.TorchSharp.Tests.Services;

public sealed class FeatureVectorSymmetryTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public void NeuralPredictionsMatchForEquivalentPerspectives(GameModus modus)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        SymmetryTestData.AddRollHistory(board, 3);
        board.BearOffChecker(true, 3);
        board.BearOffChecker(false, 5);

        var invertedBoard = board.InvertBoard();
        SymmetryTestData.AddRollHistory(invertedBoard, 3);

        var extractor = FeatureVectorExtractorFactory.Create(modus);
        var model = SymmetryTestData.CreateAsymmetricModel();
        var activeBlackFeatures = extractor.Extract(model, board, false);
        var invertedActiveWhiteFeatures = extractor.Extract(model, invertedBoard, true);

        var outComeType = modus is GameModus.Plakoto or GameModus.Fevga
            ? GameOutcomeOutputMode.LegacyIndependentSigmoid
            : GameOutcomeOutputMode.MonotonicCumulative;
        var net = NetModelFactory.CreateNew(modus, CPU, outComeType, NetArchitecture.A);
        net.Eval();

        using var activeBlackInput = tensor(activeBlackFeatures, device: CPU).unsqueeze(0);
        using var invertedActiveWhiteInput = tensor(invertedActiveWhiteFeatures, device: CPU).unsqueeze(0);
        using var activeBlackPrediction = net.Forward(activeBlackInput);
        using var invertedActiveWhitePrediction = net.Forward(invertedActiveWhiteInput);

        Assert.Equal(
            activeBlackPrediction.data<float>().ToArray(),
            invertedActiveWhitePrediction.data<float>().ToArray());
    }
}
