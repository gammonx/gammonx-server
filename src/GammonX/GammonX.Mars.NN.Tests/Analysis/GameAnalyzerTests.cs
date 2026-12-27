using GammonX.Engine.Analysis;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Analysis;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Stubs;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

namespace GammonX.Mars.NN.Tests.Analysis;

public class GameAnalyzerTests
{
    private static readonly Guid WhitePlayer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BlackPlayer = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid GameId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly AwayScore FiveAwayEach = new() { Player = 5, Opponent = 5 };

    [Fact]
    public async Task PlayingTheHitIsBestAndSkippingItIsABlunder()
    {
        // Arrange
        // white may hit the black blot on 13 with the 3 of a 3-1
        var hit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: null, (10, 13), (20, 21));
        var noHit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: null, (20, 23), (20, 21));
        var game = CreateGame(matchLength: null, hit, noHit);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var hitAnalysis = Assert.IsType<CheckerDecisionAnalysis>(analysis.Decisions[0]);
        Assert.Equal(DecisionClass.Best, hitAnalysis.Class);
        Assert.Equal(0d, hitAnalysis.Loss, 10);

        var noHitAnalysis = Assert.IsType<CheckerDecisionAnalysis>(analysis.Decisions[1]);
        Assert.True(noHitAnalysis.IsCounted);
        Assert.Equal(DecisionClass.Blunder, noHitAnalysis.Class);
        Assert.Null(noHitAnalysis.MwcLoss);
        Assert.Equal(0d, noHitAnalysis.Candidates[0].Loss, 10);
        var played = Assert.Single(noHitAnalysis.Candidates, candidate => candidate.IsPlayed);
        Assert.Equal(noHitAnalysis.Loss, played.Loss, 10);
        // The pip-count test evaluator predicts singles only.
        Assert.All(noHitAnalysis.Candidates, candidate =>
        {
            Assert.NotNull(candidate.GameWinProbability);
            Assert.Equal(candidate.Value, 2 * candidate.GameWinProbability.Value - 1, 6);
        });
    }

    [Fact]
    public async Task MatchPlayConvertsTheMatchWinningChanceLossToEmg()
    {
        // Arrange
        var noHit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: FiveAwayEach, (20, 23), (20, 21));
        var game = CreateGame(matchLength: 5, noHit);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var decision = analysis.Decisions.Single();
        Assert.NotNull(decision.MwcLoss);
        var swing = MatchEquityCalculator.GetMET(4, 5) - MatchEquityCalculator.GetMET(5, 4);
        Assert.Equal(2d * decision.MwcLoss!.Value / swing, decision.Loss, 10);
    }

    [Fact]
    public async Task ALuckyRollHasPositiveLuckAndAnUnluckyRollNegativeLuck()
    {
        // Arrange
        var hittingRoll = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: null, (10, 13), (20, 21));
        // a 4-2 moves fewer pips than an average roll and cannot hit
        var missingRoll = CheckerWithFirstLegalPlay(HitPosition(), isWhite: true, dice: [4, 2]);
        var game = CreateGame(matchLength: null, hittingRoll, missingRoll);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var lucky = Assert.IsType<CheckerDecisionAnalysis>(analysis.Decisions[0]);
        var unlucky = Assert.IsType<CheckerDecisionAnalysis>(analysis.Decisions[1]);
        Assert.True(lucky.Luck > 0d);
        Assert.True(unlucky.Luck < 0d);
        Assert.Equal(!missingRoll.IsForced, unlucky.IsCounted);
    }

    [Fact]
    public async Task SummaryCountsTheDecisionsAndTheLuckOfBothPlayers()
    {
        // Arrange
        var hit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: null, (10, 13), (20, 21));
        var noHit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: null, (20, 23), (20, 21));
        var black = CheckerWithFirstLegalPlay(HitPosition(), isWhite: false, dice: [5, 2]);
        var game = CreateGame(matchLength: null, hit, noHit, black);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var whiteChecker = analysis.Decisions.Where(decision => decision.Record.IsWhite).Cast<CheckerDecisionAnalysis>().ToList();
        var blackChecker = analysis.Decisions.Where(decision => !decision.Record.IsWhite).Cast<CheckerDecisionAnalysis>().ToList();

        Assert.Equal(WhitePlayer, analysis.White.PlayerId);
        Assert.Equal(1, analysis.White.Checker.Best);
        Assert.Equal(1, analysis.White.Checker.Blunder);
        Assert.Equal(2, analysis.White.Checker.Total);
        Assert.Equal(whiteChecker.Sum(decision => decision.Loss), analysis.White.CheckerEquityLoss, 10);
        Assert.Equal(whiteChecker.Sum(decision => decision.Luck), analysis.White.Luck, 10);
        Assert.Equal(blackChecker.Sum(decision => decision.Luck), analysis.White.OpponentLuck, 10);
        Assert.Equal(analysis.White.Luck, analysis.Black.OpponentLuck, 10);
        Assert.Null(analysis.White.MwcLoss);
        Assert.Equal(0, analysis.White.Cube.Total);
    }

    [Fact]
    public async Task CubeDecisionsAreGradedAgainstTheBestAction()
    {
        // Arrange
        // white is on roll and wins 85 % of the race, so black has to pass a double
        var noDouble = Cube(RacePosition(), isWhite: true, CubeAction.NoDouble, FiveAwayEach);
        var take = Cube(RacePosition(), isWhite: false, CubeAction.Take, FiveAwayEach);
        var game = CreateGame(matchLength: 5, noDouble, take);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var noDoubleAnalysis = Assert.IsType<CubeDecisionAnalysis>(analysis.Decisions[0]);
        Assert.True(noDoubleAnalysis.IsCounted);
        Assert.Equal(CubeAction.Double, noDoubleAnalysis.BestAction);
        Assert.Equal(DecisionClass.Blunder, noDoubleAnalysis.Class);

        var takeAnalysis = Assert.IsType<CubeDecisionAnalysis>(analysis.Decisions[1]);
        Assert.Equal(CubeAction.Pass, takeAnalysis.BestAction);
        Assert.True(takeAnalysis.Loss > 0d);

        Assert.Equal(1, analysis.White.Cube.Total);
        Assert.Equal(1, analysis.Black.Cube.Total);
        Assert.Equal(noDoubleAnalysis.Loss, analysis.White.CubeEquityLoss, 10);
    }

    [Fact]
    public async Task CashGameCubeDecisionsAreNotAnalysed()
    {
        // Arrange
        var noDouble = Cube(RacePosition(), isWhite: true, CubeAction.NoDouble, score: null);
        var game = CreateGame(matchLength: null, noDouble);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(analysis.Decisions);
        Assert.Equal(0, analysis.White.Cube.Total);
    }

    [Fact]
    public async Task TwoPlyAnalysisIsDeterministic()
    {
        // Arrange
        var noHit = Checker(HitPosition(), isWhite: true, dice: [3, 1], score: FiveAwayEach, (20, 23), (20, 21));
        var game = CreateGame(matchLength: 5, noHit);
        var analyzer = CreateAnalyzer(SearchDepth.TwoPly);

        // Act
        var first = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);
        var second = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(first.Decisions[0].Loss > 0d);
        Assert.Equal(first.Decisions[0].Loss, second.Decisions[0].Loss);
        Assert.Equal(first.White.Luck, second.White.Luck);
        Assert.StartsWith("Backgammon:", first.Version);
        Assert.Contains("/2ply/", first.Version);
    }

    [Theory]
    [InlineData("BackgammonGameHistory.txt")]
    [InlineData("PortesGameHistory.txt")]
    [InlineData("PlakotoGameHistory.txt")]
    [InlineData("FevgaGameHistory.txt")]
    public async Task RecordedGamesAreAnalysedEndToEnd(string fileName)
    {
        // Arrange
        var history = new MATParser().ParseGame(File.ReadAllText(Path.Combine("Data", "History", fileName)));
        var context = new GameReplayContext { MatchLength = 7, WhitePoints = 0, BlackPoints = 0 };
        var game = new MatchReplayService().ReplayGame(history, context, TestContext.Current.CancellationToken);
        var analyzer = CreateAnalyzer();

        // Act
        var analysis = await analyzer.AnalyzeAsync(game, TestContext.Current.CancellationToken);

        // Assert
        var checkerRecords = game.Decisions.OfType<CheckerDecisionRecord>().ToList();
        var checkerAnalyses = analysis.Decisions.OfType<CheckerDecisionAnalysis>().ToList();
        Assert.Equal(checkerRecords.Count, checkerAnalyses.Count);

        var unforced = checkerRecords.Count(record => !record.IsForced);
        Assert.Equal(unforced, analysis.White.Checker.Total + analysis.Black.Checker.Total);
        Assert.All(checkerAnalyses, decision => Assert.True(double.IsFinite(decision.Luck)));
        Assert.All(analysis.Decisions, decision => Assert.True(decision.Loss >= 0d));
        Assert.Equal(analysis.White.Luck, analysis.Black.OpponentLuck, 10);
        Assert.StartsWith($"{history.Modus}:", analysis.Version);
    }

    private static GameAnalyzer CreateAnalyzer(SearchDepth referenceDepth = SearchDepth.OnePly)
    {
        var neural = new PipCountNeuralEvalService();
        var options = new AnalysisOptions { ReferenceDepth = referenceDepth };
        return new GameAnalyzer(modus => FeatureEvalServiceFactory.Create(modus, neural), options);
    }

    private static GameReplay CreateGame(int? matchLength, params DecisionRecord[] decisions)
    {
        return new GameReplay
        {
            GameId = GameId,
            Modus = GameModus.Backgammon,
            WhitePlayerId = WhitePlayer,
            BlackPlayerId = BlackPlayer,
            WinnerId = WhitePlayer,
            Points = 1,
            Context = new GameReplayContext { MatchLength = matchLength, WhitePoints = 0, BlackPoints = 0 },
            Decisions = decisions,
            FinalBoard = CreateBoardContract(HitPosition()),
        };
    }

    private static CheckerDecisionRecord Checker(int[] fields, bool isWhite, int[] dice, AwayScore? score, params (int From, int To)[] moves)
    {
        var played = new MoveSequenceModel();
        played.Moves.AddRange(moves.Select(move => new MoveModel(move.From, move.To)));
        return CreateChecker(fields, isWhite, dice, score, played);
    }

    private static CheckerDecisionRecord CheckerWithFirstLegalPlay(int[] fields, bool isWhite, int[] dice)
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard(CreateBoardContract(fields));
        var sequences = boardService.GetUniqueLegalMoveSequences(board, isWhite, dice, TestContext.Current.CancellationToken);
        var played = sequences.Length == 0 ? new MoveSequenceModel() : sequences[0];
        return CreateChecker(fields, isWhite, dice, null, played);
    }

    private static CheckerDecisionRecord CreateChecker(int[] fields, bool isWhite, int[] dice, AwayScore? score, MoveSequenceModel played)
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard(CreateBoardContract(fields));
        var legalCount = boardService.GetUniqueLegalMoveSequences(board, isWhite, dice, TestContext.Current.CancellationToken).Length;

        return new CheckerDecisionRecord
        {
            GameId = GameId,
            Modus = GameModus.Backgammon,
            TurnIndex = 10,
            PlayerId = isWhite ? WhitePlayer : BlackPlayer,
            IsWhite = isWhite,
            Board = CreateBoardContract(fields),
            CubeValue = 1,
            CubeOwner = null,
            Score = score,
            Dice = dice,
            PlayedSequence = played,
            LegalSequenceCount = legalCount,
        };
    }

    private static CubeDecisionRecord Cube(int[] fields, bool isWhite, CubeAction action, AwayScore? score)
    {
        return new CubeDecisionRecord
        {
            GameId = GameId,
            Modus = GameModus.Backgammon,
            TurnIndex = 10,
            PlayerId = isWhite ? WhitePlayer : BlackPlayer,
            IsWhite = isWhite,
            Board = CreateBoardContract(fields),
            CubeValue = 1,
            CubeOwner = null,
            Score = score,
            Action = action,
        };
    }

    private static BoardModelContract CreateBoardContract(int[] fields)
    {
        return new BoardModelContract
        {
            Fields = fields.ToArray(),
            DoublingCubeValue = 1,
        };
    }

    /// <summary>
    /// White (negative) moves up, black (positive) moves down. White has a straggler on 10 and black a blot on 13.
    /// </summary>
    private static int[] HitPosition()
    {
        var fields = new int[24];
        fields[20] = -14;
        fields[10] = -1;
        fields[3] = 14;
        fields[13] = 1;
        return fields;
    }

    /// <summary>
    /// A race: white needs 90 pips, black 116 pips, so white on roll wins 85 % with the pip count stub.
    /// </summary>
    private static int[] RacePosition()
    {
        var fields = new int[24];
        fields[18] = -15;
        fields[6] = 14;
        fields[17] = 1;
        return fields;
    }
}
