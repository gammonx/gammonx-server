using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Enums;

namespace GammonX.Engine.Tests.Services;

public sealed class PositionIdTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningBoardUsesStandardId(bool nextIsWhite)
    {
        var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
        Assert.Equal("4HPwATDgc/ABMA", PositionId.Encode(board, nextIsWhite));
    }

    [Fact]
    public void WildBgRaceFixturePreservesRollerAndBearoffsInBothOrientations()
    {
        const string id = "bPdVAACvAAAAAA"; // WildBG race 0022, first record
        int[] expected = [0, 0, 2, 2, 3, 5, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -1, -1, -4];

        var white = PositionId.Decode(id, true);
        var black = PositionId.Decode(id, false);

        Assert.Equal(expected, white.Fields);
        Assert.Equal(9, white.BearOffCountWhite);
        Assert.Equal(0, white.BearOffCountBlack);
        Assert.Equal(expected.Reverse().Select(n => -n), black.Fields);
        Assert.Equal(9, black.BearOffCountBlack);
        Assert.Equal(id, PositionId.Encode(white, true));
        Assert.Equal(id, PositionId.Encode(black, false));
    }

    [Theory]
    [InlineData("4HPhASjgc/ABMA", 0)] // WildBG contact 0021
    [InlineData("zGbiIQgxH/AAWA", 1)] // WildBG converter's on-roll bar fixture
    public void WildBgContactPositionsRoundTrip(string id, int bar)
    {
        var board = PositionId.Decode(id, true);
        var bars = Assert.IsAssignableFrom<IHomeBarModel>(board);

        Assert.Equal(bar, bars.HomeBarCountWhite);
        Assert.Equal(0, bars.HomeBarCountBlack);
        Assert.Equal(id, PositionId.Encode(board, true));
        Assert.Equal(id, PositionId.Encode(board.InvertBoard(), false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("4HPwATDgc/ABMA==")]
    [InlineData("4HPwATDgc/ABM!")]
    [InlineData("4HPwATDgc/ABMB")] // Nonzero Base64 padding bits
    [InlineData("AQAAAAAAAgAAAA")] // Both players on the same point
    [InlineData("AAAAAAAAAAAAgA")] // Set bit beyond the last bar
    [InlineData("//8AAAAAAAAAAA")] // Sixteen checkers on one point
    public void RejectsInvalidId(string id)
    {
        Assert.Throws<FormatException>(() => PositionId.Decode(id, true));
    }
}
