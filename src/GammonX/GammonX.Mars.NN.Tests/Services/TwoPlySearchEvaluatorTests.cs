using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.NN.Tests.Services
{
    public partial class TwoPlySearchEvaluatorTests
    {
        [Fact]
        public async Task UsesBackgammonDiceProbabilities()
        {
            var harness = CreateHarness(
                rolls =>
                {
                    var marker = rolls.Length == 4 ? 100 : 0;
                    return [CreateSequence(marker)];
                });
            var score = await EvaluateMarkersAsync(harness, true, (marker, _) => marker);

            Assert.Equal(-600d / 36d, score.Equity, 10);
            Assert.Equal(21, harness.RequestedRolls.Count);
            Assert.Equal(36, harness.RequestedRolls.Sum(rolls => rolls.Length == 4 ? 1 : 2));
        }

        [Fact]
        public async Task SelectsTheBestOpponentResponseForEachRollBeforeAveraging()
        {
            var harness = CreateHarness(
                rolls =>
                {
                    var rollKey = rolls.Length == 4
                        ? rolls[0] * 10 + rolls[0]
                        : rolls[0] * 10 + rolls[1];
                    return [CreateSequence(rollKey), CreateSequence(rollKey + 100)];
                });
            var score = await EvaluateMarkersAsync(harness, true, (marker, _) => marker);

            var expected = 0d;
            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++)
                {
                    var rollKey = die1 * 10 + die2;
                    var rollWeight = die1 == die2 ? 1d : 2d;
                    expected -= rollWeight * (rollKey + 100) / 36d;
                }
            }

            Assert.Equal(expected, score.Equity, 10);
        }

        [Fact]
        public async Task ScoresRepliesInFullBatchesAfterRestoringTheWorkingBoard()
        {
            // two distinct replies per roll, so no position repeats and every reply is a row
            var harness = CreateHarness(rolls => [CreateSequence(RollKey(rolls) * 10 + 1), CreateSequence(RollKey(rolls) * 10 + 2)]);
            var batchSizes = new List<int>();
            IBoardModel? working = null;
            var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, board => working = CloneBoard(board));

            var score = await evaluator.EvaluateAsync(harness.Board.Object, true,
                (board, _) => new PreparedPosition([board.Fields[0]]),
                async positions =>
                {
                    await Task.Yield();
                    var markers = positions.Select(position => position.Features![0]).ToArray();
                    Assert.Equal(Enumerable.Range(0, positions.Count).Select(index => (float)(index % 2 + 1)), markers.Select(marker => marker % 10));
                    Assert.Equal(0, working!.Fields[0]);
                    batchSizes.Add(positions.Count);
                    return markers.Select(marker => new EvalResult(marker, null)).ToArray();
                }, TestContext.Current.CancellationToken);

            var expected = 0d;
            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++)
                {
                    expected -= (die1 == die2 ? 1d : 2d) * ((die1 * 10 + die2) * 10 + 2) / 36d;
                }
            }
            Assert.Equal(expected, score.Equity, 10);
            Assert.Equal(new[] { 32, 10 }, batchSizes);
            Assert.Equal(0, working!.Fields[0]);
            Assert.Equal(0, harness.Fields[0]);
        }

        [Fact]
        public async Task MaximizesNegativeOpponentScoreBeforeNegatingIt()
        {
            var harness = CreateHarness(_ => [CreateSequence(-8), CreateSequence(-2)]);
            var score = await EvaluateMarkersAsync(harness, true, (marker, _) => marker);

            Assert.Equal(2d, score.Equity, 10);
        }

        [Theory]
        [InlineData(-3.0, 3.0)]
        [InlineData(-0.75, 0.75)]
        [InlineData(0.0, 0.0)]
        [InlineData(0.75, -0.75)]
        [InlineData(3.0, -3.0)]
        public async Task PreservesLeafEquityUnitsWhenConvertingPerspective(
            double opponentEquity,
            double expectedActivePlayerEquity)
        {
            var harness = CreateHarness(_ => [CreateSequence(1)]);

            var score = await EvaluateMarkersAsync(harness, true, (_, _) => opponentEquity);

            Assert.Equal(expectedActivePlayerEquity, score.Equity, 10);
            Assert.InRange(score.Equity, -3.0, 3.0);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task PassesWhenOpponentHasNoLegalResponseAndRestoresTheBoard(
            bool rootIsWhite,
            bool expectedOpponentIsWhite)
        {
            var harness = CreateHarness(_ => [] , initialMarker: 7);
            var perspectives = new List<bool>();

            var score = await EvaluateMarkersAsync(
                harness,
                rootIsWhite,
                (marker, isWhite) =>
                {
                    perspectives.Add(isWhite);
                    return marker;
                });

            Assert.Equal(-7d, score.Equity, 10);
            // every passing roll scores the same root position, so it is scored once
            Assert.Single(perspectives);
            Assert.All(perspectives, perspective => Assert.Equal(expectedOpponentIsWhite, perspective));
            Assert.Equal(7, harness.Fields[0]);
            Assert.Empty(harness.UndoneMoves);
        }

        [Fact]
        public async Task RejectsMissingPassScoreInsteadOfReturningInfinity()
        {
            var harness = CreateHarness(_ => []);
            var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, CloneBoard);

            await Assert.ThrowsAsync<InvalidDataException>(() => evaluator.EvaluateAsync(harness.Board.Object, true,
                (board, _) => new PreparedPosition([board.Fields[0]]),
                _ => Task.FromResult(Array.Empty<EvalResult>()),
                TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task UndoesOpponentMovesInReverseOrder()
        {
            var harness = CreateHarness(_ => [CreateSequence(1, 2)]);

            await EvaluateMarkersAsync(harness, true, (marker, _) => marker);

            Assert.Equal(0, harness.Fields[0]);
            Assert.Equal(42, harness.UndoneMoves.Count);
            Assert.Equal((1, 2), (harness.UndoneMoves[0].From, harness.UndoneMoves[0].To));
            Assert.Equal((0, 1), (harness.UndoneMoves[1].From, harness.UndoneMoves[1].To));
        }

        [Fact]
        public async Task RestoresAHitDuringRealBackgammonTraversal()
        {
            var fields = new int[24];
            fields[0] = -14;
            fields[22] = -1;
            fields[23] = 15;

            await AssertRealBackgammonTraversalRestoresBoard(fields);
        }

        [Fact]
        public async Task RestoresAHomeBarEntryDuringRealBackgammonTraversal()
        {
            var fields = new int[24];
            fields[0] = -4;
            fields[18] = -2;
            fields[19] = -2;
            fields[20] = -2;
            fields[21] = -2;
            fields[22] = -2;
            fields[23] = -1;
            fields[10] = 14;

            await AssertRealBackgammonTraversalRestoresBoard(fields, homeBarCountBlack: 1);
        }

        [Fact]
        public async Task RestoresABearOffDuringRealBackgammonTraversal()
        {
            var fields = new int[24];
            fields[5] = 15;
            fields[23] = -15;

            await AssertRealBackgammonTraversalRestoresBoard(fields);
        }

        private static Task<EvalResult> EvaluateMarkersAsync(
            Harness harness,
            bool rootIsWhite,
            Func<int, bool, double> scoreMarker)
        {
            var evaluator = new TwoPlySearchEvaluator(harness.BoardService.Object, CloneBoard);
            // the prepared row captures the marker and perspective, since the working board is restored before scoring
            return evaluator.EvaluateAsync(harness.Board.Object, rootIsWhite,
                (board, isWhite) => new PreparedPosition([board.Fields[0], isWhite ? 1f : 0f]),
                positions =>
                {
                    var scores = positions
                        .Select(position => new EvalResult(scoreMarker((int)position.Features![0], position.Features[1] == 1f), null))
                        .ToArray();
                    return Task.FromResult(scores);
                },
                TestContext.Current.CancellationToken);
        }

        private static int RollKey(int[] rolls)
        {
            return rolls.Length == 4 ? rolls[0] * 11 : rolls[0] * 10 + rolls[1];
        }

        private static IBoardModel CloneBoard(IBoardModel board)
        {
            var clone = new Mock<IBoardModel>();
            clone.SetupGet(model => model.Fields).Returns(board.Fields.ToArray());
            return clone.Object;
        }

        private static Harness CreateHarness(
            Func<int[], MoveSequenceModel[]> getResponses,
            int initialMarker = 0)
        {
            var fields = new int[24];
            fields[0] = initialMarker;
            var board = new Mock<IBoardModel>();
            board.SetupGet(model => model.Fields).Returns(fields);

            var boardService = new Mock<IBoardService>();
            var requestedRolls = new List<int[]>();
            var undoStacks = new Dictionary<IBoardModel, Stack<(int Marker, MoveModel Move)>>();
            var undoneMoves = new List<MoveModel>();

            boardService
                .Setup(service => service.GetUniqueLegalMoveSequences(
                    It.IsAny<IBoardModel>(),
                    It.IsAny<bool>(),
                    It.IsAny<int[]>(), It.IsAny<CancellationToken>()))
                .Returns((IBoardModel _, bool _, int[] rolls, CancellationToken _) =>
                {
                    requestedRolls.Add(rolls.ToArray());
                    return getResponses(rolls);
                });

            boardService
                .Setup(service => service.ApplyLegalMove(
                    It.IsAny<IBoardModel>(),
                    It.IsAny<int>(),
                    It.IsAny<int>(),
                    It.IsAny<bool>(),
                    It.IsAny<MoveUndoLog>()))
                .Callback<IBoardModel, int, int, bool, MoveUndoLog>((position, from, to, _, _) =>
                {
                    if (!undoStacks.TryGetValue(position, out var stack))
                    {
                        stack = new Stack<(int Marker, MoveModel Move)>();
                        undoStacks.Add(position, stack);
                    }
                    stack.Push((position.Fields[0], new MoveModel(from, to)));
                    position.Fields[0] = to;
                });

            boardService
                .Setup(service => service.UndoLegalMove(
                    It.IsAny<IBoardModel>(),
                    It.IsAny<MoveUndoLog>()))
                .Callback<IBoardModel, MoveUndoLog>((position, _) =>
                {
                    var (marker, move) = undoStacks[position].Pop();
                    undoneMoves.Add(move);
                    position.Fields[0] = marker;
                });


            return new Harness(board, boardService, fields, requestedRolls, undoneMoves);
        }

        private static MoveSequenceModel CreateSequence(params int[] markers)
        {
            var sequence = new MoveSequenceModel();
            for (var index = 0; index < markers.Length; index++)
            {
                var from = index == 0 ? 0 : markers[index - 1];
                sequence.Moves.Add(new MoveModel(from, markers[index]));
            }

            return sequence;
        }

        private static async Task AssertRealBackgammonTraversalRestoresBoard(
            int[] fields,
            int homeBarCountWhite = 0,
            int homeBarCountBlack = 0)
        {
            var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
            var board = boardService.CreateBoard(new BoardModelContract
            {
                Fields = fields,
                HomeBarCountWhite = homeBarCountWhite,
                HomeBarCountBlack = homeBarCountBlack
            });
            boardService.AddRollEventToHistory(board, true, [6, 6]);

            var expectedFields = board.Fields.ToArray();
            var expectedHistory = board.History.Events.ToArray();
            var expectedBearOffWhite = board.BearOffCountWhite;
            var expectedBearOffBlack = board.BearOffCountBlack;

            var evaluator = new TwoPlySearchEvaluator(boardService);
            await evaluator.EvaluateAsync(board, true,
                (_, _) => new PreparedPosition([0f]),
                positions => Task.FromResult(new EvalResult[positions.Count]),
                TestContext.Current.CancellationToken);

            Assert.Equal(expectedFields, board.Fields);
            Assert.Equal(expectedBearOffWhite, board.BearOffCountWhite);
            Assert.Equal(expectedBearOffBlack, board.BearOffCountBlack);
            Assert.Equal(homeBarCountWhite, ((IHomeBarModel)board).HomeBarCountWhite);
            Assert.Equal(homeBarCountBlack, ((IHomeBarModel)board).HomeBarCountBlack);
            Assert.Equal(expectedHistory, board.History.Events.ToArray());
        }

        private sealed record Harness(
            Mock<IBoardModel> Board,
            Mock<IBoardService> BoardService,
            int[] Fields,
            List<int[]> RequestedRolls,
            List<MoveModel> UndoneMoves);
    }
}
