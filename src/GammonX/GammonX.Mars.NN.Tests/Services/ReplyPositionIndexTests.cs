using GammonX.Engine.Services;

using GammonX.Mars.NN.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Tests.Services;

public class ReplyPositionIndexTests
{
    [Fact]
    public void SamePositionGetsTheSameIdRegardlessOfHistory()
    {
        // Arrange
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var first = boardService.CreateBoard();
        var second = boardService.CreateBoard();
        boardService.AddRollEventToHistory(second, true, [6, 5]);
        var index = new ReplyPositionIndex();

        // Act
        var firstId = index.GetOrAdd(first, out var firstAdded);
        var secondId = index.GetOrAdd(second, out var secondAdded);

        // Assert
        Assert.True(firstAdded);
        Assert.False(secondAdded);
        Assert.Equal(firstId, secondId);
        Assert.Equal(1, index.Count);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("bearoff")]
    [InlineData("pins")]
    public void BarBearOffAndPinsAreSeparatePositions(string difference)
    {
        // Arrange
        var modus = difference == "pins" ? GameModus.Plakoto : GameModus.Backgammon;
        var boardService = BoardServiceFactory.Create(modus);
        var fields = new int[24];
        fields[6] = -2;
        fields[12] = 2;
        var baseline = new BoardModelContract { Fields = fields, PinnedFields = new int[24] };
        var changed = new BoardModelContract { Fields = fields.ToArray(), PinnedFields = new int[24] };
        switch (difference)
        {
            case "bar": changed.HomeBarCountWhite = 1; break;
            case "bearoff": changed.BearOffCountBlack = 1; break;
            case "pins": changed.PinnedFields[12] = -1; break;
        }
        var index = new ReplyPositionIndex();

        // Act
        var baselineId = index.GetOrAdd(boardService.CreateBoard(baseline), out _);
        var changedId = index.GetOrAdd(boardService.CreateBoard(changed), out var added);

        // Assert
        Assert.True(added);
        Assert.NotEqual(baselineId, changedId);
    }

    [Fact]
    public void ClearRestartsTheIds()
    {
        // Arrange
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var start = boardService.CreateBoard();
        var fields = new int[24];
        fields[0] = -15;
        fields[23] = 15;
        var other = boardService.CreateBoard(new BoardModelContract { Fields = fields });
        var index = new ReplyPositionIndex();
        index.GetOrAdd(start, out _);

        // Act
        index.Clear();
        var otherId = index.GetOrAdd(other, out var added);

        // Assert
        Assert.True(added);
        Assert.Equal(0, otherId);
        Assert.Equal(1, index.Count);
    }
}
