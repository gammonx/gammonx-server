using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Tests.Services;

public sealed class FeatureVectorSymmetryTests
{
    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public void EquivalentActivePlayerPerspectivesProduceTheSameFeatures(GameModus modus)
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

        Assert.Equal(activeBlackFeatures.Length, extractor.FeatureCount);
        Assert.Equal(invertedActiveWhiteFeatures, activeBlackFeatures);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Fevga)]
    [InlineData(GameModus.Plakoto)]
    public void TurnFeatureUsesTheModelAndBearOffFeaturesUseTheCanonicalBoard(GameModus modus)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        SymmetryTestData.AddRollHistory(board, 3);
        board.BearOffChecker(true, 3);
        board.BearOffChecker(false, 5);

        var extractor = FeatureVectorExtractorFactory.Create(modus);
        var model = NormalizedEvalResultModel.From(new EvalResultModel { TurnNumber = 17 }, modus);
        var features = extractor.Extract(model, board, false);
        var metadataOffset = modus == GameModus.Plakoto ? 2 : 0;

        Assert.Equal(5f / 15f, features[21 + metadataOffset]);
        Assert.Equal(3f / 15f, features[22 + metadataOffset]);
        Assert.Equal((float)(17d / 117d), features[23 + metadataOffset]);
        Assert.Equal(0f, features[20 + metadataOffset]);
    }
}
