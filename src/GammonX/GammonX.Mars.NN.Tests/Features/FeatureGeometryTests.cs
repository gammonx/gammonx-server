using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Features;

using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.NN.Tests.Features;

public sealed class FeatureGeometryTests
{
    public static IEnumerable<object[]> Players() =>
        new[] { GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Fevga, GameModus.Plakoto }
            .SelectMany(mode => new[] { true, false }.Select(white => new object[] { mode, white }));

    [Theory]
    [MemberData(nameof(Players))]
    public void TablesMatchTheBoardOperators(GameModus mode, bool white)
    {
        // Arrange
        var board = BoardServiceFactory.Create(mode).CreateBoard();
        var start = white ? board.StartRangeWhite.Start.Value : board.StartRangeBlack.Start.Value;

        // Act
        var geometry = FeatureGeometry.Of(board, white);

        // Assert
        for (var index = 0; index < board.Fields.Length; index++)
        {
            Assert.Equal(board.RecoverRollOperator(white, start, index), geometry.MovementPositions[index]);
            Assert.Equal(board.MoveOperator(white, start, index), geometry.BoardIndices[index]);
        }
    }

    [Fact]
    public void AnotherBoardTypeOfTheSameModusGetsItsOwnTables()
    {
        // Arrange
        var real = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
        var reversed = new Mock<IBoardModel>();
        reversed.SetupGet(board => board.Modus).Returns(GameModus.Backgammon);
        reversed.SetupGet(board => board.Fields).Returns(new int[24]);
        reversed.SetupGet(board => board.StartRangeWhite).Returns(new System.Range(0, 5));
        reversed.SetupGet(board => board.RecoverRollOperator).Returns((_, _, index) => 23 - index);
        reversed.SetupGet(board => board.MoveOperator).Returns((_, _, position) => 23 - position);

        // Act
        var realGeometry = FeatureGeometry.Of(real, true);
        var reversedGeometry = FeatureGeometry.Of(reversed.Object, true);
        var realAgain = FeatureGeometry.Of(real, true);

        // Assert
        Assert.Equal(23, reversedGeometry.MovementPositions[0]);
        Assert.Equal(0, realGeometry.MovementPositions[0]);
        Assert.Equal(0, realAgain.MovementPositions[0]);
    }
}
