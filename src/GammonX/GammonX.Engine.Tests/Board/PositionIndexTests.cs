using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Engine.Board;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Tests.Board;

public class PositionIndexTests
{
    [Fact]
    public void SamePositionGetsTheSameIdRegardlessOfHistory()
    {
        // Arrange
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var first = boardService.CreateBoard();
        var second = boardService.CreateBoard();
        boardService.AddRollEventToHistory(second, true, [6, 5]);
        var index = new PositionIndex();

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
        var index = new PositionIndex();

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
        var index = new PositionIndex();
        index.GetOrAdd(start, out _);

        // Act
        index.Clear();
        var otherId = index.GetOrAdd(other, out var added);

        // Assert
        Assert.True(added);
        Assert.Equal(0, otherId);
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void RefillingAClearedIndexDoesNotAllocate()
    {
        // Arrange
        var boardService = BoardServiceFactory.Create(GameModus.Plakoto);
        var boards = new List<IBoardModel>();
        for (var index = 0; index < 300; index++)
        {
            var fields = new int[24];
            fields[index % 24] = -(1 + index / 24);
            fields[23 - index % 24] += 1;
            boards.Add(boardService.CreateBoard(new BoardModelContract { Fields = fields, PinnedFields = new int[24] }));
        }

        var positionIndex = new PositionIndex();
        Fill(positionIndex, boards);
        positionIndex.Clear();

        // Act
        var before = GC.GetAllocatedBytesForCurrentThread();
        Fill(positionIndex, boards);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        Assert.Equal(boards.Count, positionIndex.Count);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TagsSeparateEqualPositions()
    {
        // Arrange
        var board = BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard();
        var index = new PositionIndex();

        // Act
        var firstId = index.GetOrAdd(board, 1, out var firstAdded);
        var secondId = index.GetOrAdd(board, 2, out var secondAdded);
        var repeatedId = index.GetOrAdd(board, 1, out var repeatedAdded);

        // Assert
        Assert.True(firstAdded);
        Assert.True(secondAdded);
        Assert.False(repeatedAdded);
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(firstId, repeatedId);
    }

    private static void Fill(PositionIndex positionIndex, List<IBoardModel> boards)
    {
        foreach (var board in boards)
        {
            positionIndex.GetOrAdd(board, 3, out _);
        }
    }
}
