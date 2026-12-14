using GammonX.Engine.Analysis;
using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Engine.Tests.Utils;

using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

namespace GammonX.Engine.Tests.Analysis;

public class MatchReplayServiceTests
{
    private const int MaxSelfPlayTurns = 1000;

    private static readonly Guid WhitePlayer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BlackPlayer = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly GameReplayContext MoneyPlay = new()
    {
        MatchLength = null,
        WhitePoints = 0,
        BlackPoints = 0,
    };

    [Theory]
    [InlineData("BackgammonGameHistory.txt")]
    [InlineData("PortesGameHistory.txt")]
    [InlineData("PlakotoGameHistory.txt")]
    [InlineData("FevgaGameHistory.txt")]
    public void RecordedGameReplaysToItsRecordedResult(string fileName)
    {
        // Arrange
        var history = new MATParser().ParseGame(ReadHistory(fileName));
        var service = new MatchReplayService();

        // Act
        var replay = service.ReplayGame(history, MoneyPlay, TestContext.Current.CancellationToken);

        // Assert
        var rollCount = history.Events.OfType<MatRollEvent>().Count();
        Assert.Equal(rollCount, replay.Decisions.OfType<CheckerDecisionRecord>().Count());

        var finalBoard = BoardServiceFactory.Create(history.Modus).CreateBoard(replay.FinalBoard);
        var winnerIsWhite = history.Winner == history.Player1Id;
        var result = finalBoard.ToGameResult(history.Winner, winnerIsWhite);
        Assert.Equal(history.Points, result.Points);
    }

    [Theory]
    [InlineData(GameModus.Backgammon)]
    [InlineData(GameModus.Tavla)]
    [InlineData(GameModus.Portes)]
    [InlineData(GameModus.Plakoto)]
    [InlineData(GameModus.Fevga)]
    public void SelfPlayedGameReplaysToTheSamePositionAndChoices(GameModus modus)
    {
        // Arrange
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        var expectedLegalCounts = PlayRandomGame(boardService, board, new Random(4711));
        var mat = MatHistoryWriter.WriteGame(board, Guid.NewGuid(), WhitePlayer, BlackPlayer, WhitePlayer, 1);
        var history = new MATParser().ParseGame(mat);
        var service = new MatchReplayService();

        // Act
        var replay = service.ReplayGame(history, MoneyPlay, TestContext.Current.CancellationToken);

        // Assert
        var checkerDecisions = replay.Decisions.OfType<CheckerDecisionRecord>().ToList();
        Assert.Equal(expectedLegalCounts, checkerDecisions.Select(decision => decision.LegalSequenceCount));
        Assert.Equal(expectedLegalCounts.Select(count => count <= 1), checkerDecisions.Select(decision => decision.IsForced));
        Assert.All(checkerDecisions, decision => Assert.Equal(decision.TurnIndex % 2 == 0, decision.IsWhite));

        var finalBoard = boardService.CreateBoard(replay.FinalBoard);
        Assert.True(board.Equals(finalBoard));

        // a centred cube may be doubled before every roll, but only in Backgammon
        var cubeDecisions = replay.Decisions.OfType<CubeDecisionRecord>().ToList();
        var expectedCubeDecisions = modus == GameModus.Backgammon ? checkerDecisions.Count : 0;
        Assert.Equal(expectedCubeDecisions, cubeDecisions.Count);
        Assert.All(cubeDecisions, decision => Assert.Equal(CubeAction.NoDouble, decision.Action));
    }

    [Fact]
    public void RecordedCubeActionsBecomeCubeDecisionsWithTheirCubeState()
    {
        // Arrange
        var history = new MATParser().ParseGame(ReadHistory("BackgammonGameHistory.txt"));
        var service = new MatchReplayService();

        // Act
        var replay = service.ReplayGame(history, MoneyPlay, TestContext.Current.CancellationToken);

        // Assert
        var cubeDecisions = replay.Decisions.OfType<CubeDecisionRecord>().ToList();
        var offers = history.Events.OfType<MatCubeEvent>().Count(cube => cube.Action == CubeAction.Offer);
        var takes = history.Events.OfType<MatCubeEvent>().Count(cube => cube.Action == CubeAction.Take);
        Assert.Equal(offers, cubeDecisions.Count(decision => decision.Action == CubeAction.Double));
        Assert.Equal(takes, cubeDecisions.Count(decision => decision.Action == CubeAction.Take));

        // only a player with access to the cube faces a double decision
        Assert.All(
            cubeDecisions.Where(decision => !decision.IsResponse),
            decision => Assert.True(decision.CubeOwner == null || decision.CubeOwner == decision.IsWhite));

        // a take doubles the cube and hands it to the taker
        for (var index = 0; index < replay.Decisions.Count - 1; index++)
        {
            if (replay.Decisions[index] is CubeDecisionRecord { Action: CubeAction.Take } take)
            {
                var next = replay.Decisions[index + 1];
                Assert.Equal(take.CubeValue * 2, next.CubeValue);
                Assert.Equal(take.IsWhite, next.CubeOwner);
            }
        }
    }

    [Fact]
    public void MatchReplayDerivesTheScoreBeforeEachGame()
    {
        // Arrange
        const int matchLength = 5;
        var history = new MATParser().ParseMatch(ReadHistory("TavliMatchHistory.txt"));
        var service = new MatchReplayService();

        // Act
        var replay = service.ReplayMatch(history, matchLength, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(history.Games.Count, replay.Games.Count);

        var whitePoints = 0;
        var blackPoints = 0;
        foreach (var game in replay.Games)
        {
            Assert.Equal(whitePoints, game.Context.WhitePoints);
            Assert.Equal(blackPoints, game.Context.BlackPoints);
            Assert.All(game.Decisions, decision =>
            {
                var playerPoints = decision.IsWhite ? whitePoints : blackPoints;
                var opponentPoints = decision.IsWhite ? blackPoints : whitePoints;
                Assert.Equal(matchLength - playerPoints, decision.Score!.Player);
                Assert.Equal(matchLength - opponentPoints, decision.Score.Opponent);
            });

            whitePoints += game.WinnerId == replay.WhitePlayerId ? game.Points : 0;
            blackPoints += game.WinnerId == replay.BlackPlayerId ? game.Points : 0;
        }
    }

    [Fact]
    public void ASelectedGameKeepsTheScoresFromEarlierGames()
    {
        // Arrange
        const int matchLength = 5;
        var history = new MATParser().ParseMatch(ReadHistory("TavliMatchHistory.txt"));
        var lastGame = history.Games[^1];
        var selected = new HashSet<Guid> { lastGame.Id };
        var service = new MatchReplayService();
        var earlierGames = history.Games.SkipLast(1).ToArray();

        // Act
        var replay = service.ReplayMatch(history, matchLength, TestContext.Current.CancellationToken, selected);

        // Assert
        var game = Assert.Single(replay.Games);
        Assert.Equal(lastGame.Id, game.GameId);
        Assert.Equal(earlierGames.Where(round => round.Winner == history.Player1Id).Sum(round => round.Points), game.Context.WhitePoints);
        Assert.Equal(earlierGames.Where(round => round.Winner == history.Player2Id).Sum(round => round.Points), game.Context.BlackPoints);
    }

    [Fact]
    public void MoneyPlayDecisionsHaveNoScore()
    {
        // Arrange
        var history = new MATParser().ParseMatch(ReadHistory("BackgammonMatchHistory.txt"));
        var service = new MatchReplayService();

        // Act
        var replay = service.ReplayMatch(history, null, TestContext.Current.CancellationToken);

        // Assert
        Assert.All(replay.Games.SelectMany(game => game.Decisions), decision => Assert.Null(decision.Score));
    }

    [Theory]
    [InlineData(GameModus.Backgammon, "White Roll 3 1", "White Move 0/5")]
    [InlineData(GameModus.Backgammon, "White Roll 3 1", "White Move 0/3")]
    [InlineData(GameModus.Backgammon, "Black Cube Take")]
    [InlineData(GameModus.Backgammon, "White Cube Offer", "White Roll 3 1")]
    [InlineData(GameModus.Backgammon, "White Cube Offer", "Black Cube Pass", "White Roll 3 1")]
    [InlineData(GameModus.Portes, "White Cube Offer")]
    public void IllegalHistoryIsRejected(GameModus modus, params string[] events)
    {
        // Arrange
        var mat = MatHistoryWriter.WriteGame(modus, Guid.NewGuid(), WhitePlayer, BlackPlayer, events);
        var history = new MATParser().ParseGame(mat);
        var service = new MatchReplayService();

        // Act
        var replay = () => service.ReplayGame(history, MoneyPlay, TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<InvalidDataException>(replay);
    }

    private static string ReadHistory(string fileName)
    {
        var path = Path.Combine("Data", "History", fileName);
        return File.ReadAllText(path);
    }

    private static List<int> PlayRandomGame(IBoardService boardService, IBoardModel board, Random random)
    {
        var legalCounts = new List<int>();
        var isWhite = true;

        for (var turn = 0; turn < MaxSelfPlayTurns && !IsGameOver(board); turn++)
        {
            var die1 = random.Next(1, 7);
            var die2 = random.Next(1, 7);
            var rolls = die1 == die2 ? new[] { die1, die1, die1, die1 } : [die1, die2];
            boardService.AddRollEventToHistory(board, isWhite, rolls);

            var unique = boardService.GetUniqueLegalMoveSequences(board, isWhite, rolls, TestContext.Current.CancellationToken);
            legalCounts.Add(unique.Length);

            var sequences = boardService.GetLegalMoveSequences(board, isWhite, rolls);
            if (sequences.Length > 0)
            {
                var sequence = sequences[random.Next(sequences.Length)];
                foreach (var move in sequence.Moves)
                {
                    boardService.MoveCheckerTo(board, move.From, move.To, isWhite);
                }
            }

            isWhite = !isWhite;
        }

        return legalCounts;
    }

    private static bool IsGameOver(IBoardModel board)
    {
        var bothMothersPinned = board is IPinModel { BothMothersArePinned: true };
        var bornOff = board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount;
        return bornOff || bothMothersPinned;
    }
}
