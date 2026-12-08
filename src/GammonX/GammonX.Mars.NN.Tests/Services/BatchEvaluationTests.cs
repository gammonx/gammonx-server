using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Performance.NN;

using Newtonsoft.Json;
using Moq;

namespace GammonX.Mars.NN.Tests.Services;

[Collection(nameof(PerformanceTestCollection))]
public class BatchEvaluationTests
{
    [Fact]
    public async Task ReplyGroupsStayBoundedAt32WhenWorkerLimitIsLarger()
    {
        var neural = new DeterministicNeuralService(GameModus.Backgammon, 64);
        var service = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(
            FeatureEvalServiceFactory.Create(GameModus.Backgammon, neural));
        var board = JsonConvert.DeserializeObject<BoardModelContract>(MockBoards.PerformanceBoard1);
        Assert.NotNull(board);
        await service.EvalBoardStateAsync(new FeatureEvalOptions
        {
            EvalBoardRequest = new EvalBoardRequestContract
            {
                TurnNumber = 0,
                Board = board,
                IsWhite = false,
                Modus = GameModus.Backgammon,
                BotLevel = BotLevel.Expert
            },
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = 0,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(32, neural.LargestBatch);
    }

    [Theory]
    [InlineData(GameModus.Backgammon, true)]
    [InlineData(GameModus.Backgammon, false)]
    [InlineData(GameModus.Portes, true)]
    [InlineData(GameModus.Portes, false)]
    [InlineData(GameModus.Tavla, true)]
    [InlineData(GameModus.Tavla, false)]
    [InlineData(GameModus.Fevga, true)]
    [InlineData(GameModus.Fevga, false)]
    [InlineData(GameModus.Plakoto, true)]
    [InlineData(GameModus.Plakoto, false)]
    public async Task MatchesSinglePositionScoringAndPreservesHistoryFeatures(GameModus modus, bool rootIsWhite)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        for (var turn = 0; turn < 10; turn++)
            boardService.AddRollEventToHistory(board, turn % 2 == 0, [2, 3]);
        var originalHistory = board.History.Events.ToArray();
        var neural = new DeterministicNeuralService(modus);
        var eval = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(FeatureEvalServiceFactory.Create(modus, neural));
        var request = new EvalBoardRequestContract
        {
            TurnNumber = 0,
            Board = board.ToContract(false),
            IsWhite = rootIsWhite,
            Modus = modus,
            BotLevel = BotLevel.Expert
        };
        // Contracts omit history; evaluate the search itself with history-bearing copies.
        float[] Features(IBoardModel position, bool isWhite)
        {
            var model = eval.EvalPositionForTraining(new FeatureEvalOptions
            {
                BoardContract = position.ToContract(false),
                IsWhite = isWhite,
                TurnNumber = 0,
            });
            return FeatureVectorExtractorFactory.Create(modus).Extract(model, position, isWhite);
        }

        // the reference scores every reply on its own cloned board
        var referenceFeatures = new List<float[]>();
        var bestByRoll = new double[21];
        Array.Fill(bestByRoll, double.NegativeInfinity);
        foreach (var (rollIndex, reply) in ReferenceReplies(boardService, board, !rootIsWhite))
        {
            var features = Features(reply, !rootIsWhite);
            referenceFeatures.Add(features);
            bestByRoll[rollIndex] = Math.Max(bestByRoll[rollIndex], features.Sum(value => (double)value));
        }
        var referenceEquity = WeightedReplyAverage(bestByRoll);
        Assert.Equal(originalHistory, board.History.Events.ToArray());

        IBoardModel? working = null;
        var preparedFeatures = new List<float[]>();
        var preparedEvaluator = new TwoPlySearchEvaluator(boardService, position => working = position.DeepClone(), maxBatchSize: 4);
        var preparedScore = await preparedEvaluator.EvaluateAsync(board, rootIsWhite,
            (position, white) =>
            {
                var features = Features(position, white);
                preparedFeatures.Add(features);
                return new PreparedPosition(features);
            }, async positions =>
            {
                await Task.Yield();
                Assert.NotNull(working);
                Assert.True(working.Equals(board));
                Assert.Equal(JsonConvert.SerializeObject(board.History), JsonConvert.SerializeObject(working.History));
                return positions.Select(position => new EvalResult(position.Features!.Sum(value => (double)value), null)).ToArray();
            }, TestContext.Current.CancellationToken);
        Assert.Equal(referenceEquity, preparedScore.Equity, 10);
        // repeated reply positions are prepared once, at their first occurrence
        var distinctFeatures = referenceFeatures.Distinct(NeuralInputComparer.Instance).ToList();
        Assert.True(distinctFeatures.Count < referenceFeatures.Count);
        Assert.Equal(distinctFeatures.Count, preparedFeatures.Count);
        for (var row = 0; row < distinctFeatures.Count; row++)
            Assert.Equal(distinctFeatures[row], preparedFeatures[row]);
        Assert.Equal(originalHistory, board.History.Events.ToArray());

        var score = await eval.EvalBoardStateAsync(new FeatureEvalOptions
        {
            EvalBoardRequest = request,
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = request.TurnNumber,
        }, TestContext.Current.CancellationToken);
        Assert.True(double.IsFinite(score.Equity));
        Assert.True(neural.Predictions > 0);
        Assert.True(neural.Batches > 0);
    }

    [Fact]
    public async Task TerminalRepliesAreNotSentToBatchInference()
    {
        var fields = new int[24];
        fields[0] = 1;
        fields[23] = -1;
        var neural = new DeterministicNeuralService(GameModus.Backgammon);
        var eval = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(
            FeatureEvalServiceFactory.Create(GameModus.Backgammon, neural));
        var score = await eval.EvalBoardStateAsync(new FeatureEvalOptions
        {
            EvalBoardRequest = new EvalBoardRequestContract
            {
                TurnNumber = 0,
                Board = new BoardModelContract
                {
                    Fields = fields,
                    BearOffCountWhite = 14,
                    BearOffCountBlack = 14
                },
                IsWhite = true,
                Modus = GameModus.Backgammon,
                BotLevel = BotLevel.Expert
            },
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = 0,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(-1d, score.Equity, 10);
        Assert.Equal(0, neural.Predictions);
    }

    [Theory]
    [InlineData(GameModus.Backgammon, true)]
    [InlineData(GameModus.Backgammon, false)]
    [InlineData(GameModus.Portes, true)]
    [InlineData(GameModus.Tavla, true)]
    [InlineData(GameModus.Fevga, true)]
    [InlineData(GameModus.Fevga, false)]
    [InlineData(GameModus.Plakoto, true)]
    [InlineData(GameModus.Plakoto, false)]
    public async Task OnePlyBatchesMatchCandidateWiseScoringAcrossBatchBoundaries(GameModus modus, bool isWhite)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        PlayOpening(boardService, board);
        var original = board.DeepClone();
        var history = board.History.Events.ToArray();
        // a batch cap of 4 needs several batches and a partial last batch
        var moves = CandidatesForSeveralBatches(boardService, board, isWhite);
        var neural = new DeterministicNeuralService(modus);
        var service = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(FeatureEvalServiceFactory.Create(modus, neural));

        var batched = (await service.GetCandidatesByEvalAsync(OnePlyOptions(moves), board, TestContext.Current.CancellationToken)).ToArray();

        Assert.Equal(moves.Length, neural.Predictions);
        Assert.Equal((moves.Length + 3) / 4, neural.Batches);
        Assert.True(board.Equals(original));
        Assert.Equal(history, board.History.Events.ToArray());
        foreach (var move in moves)
        {
            var single = Assert.Single(await service.GetCandidatesByEvalAsync(OnePlyOptions([move]), board, TestContext.Current.CancellationToken));
            var row = Assert.Single(batched, candidate => candidate.MoveSequence.Equals(move));
            Assert.Equal(single.Equity, row.Equity, 12);
            Assert.Equal(single.Prediction, row.Prediction);
            Assert.Equal(JsonConvert.SerializeObject(single.EvalResult), JsonConvert.SerializeObject(row.EvalResult));
        }
        Assert.True(board.Equals(original));

        FeatureEvalOptions OnePlyOptions(IReadOnlyList<MoveSequenceModel> candidates)
        {
            return new FeatureEvalOptions
            {
                Candidates = candidates,
                IsWhite = isWhite,
                TurnNumber = 4,
                ContactWeights = EvalWeights.GetContactWeights(modus),
                BotLevel = BotLevel.Hard,
            };
        }
    }

    [Fact]
    public async Task OnePlyTerminalCandidateKeepsItsExactResultBetweenNeuralCandidates()
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        // white checkers are negative and bear off behind field 23
        var fields = new int[24];
        fields[22] = -1;
        fields[23] = -1;
        fields[0] = 1;
        var board = boardService.CreateBoard(new BoardModelContract
        {
            Fields = fields, BearOffCountWhite = 13, BearOffCountBlack = 14
        });
        var original = board.DeepClone();
        // a single die moves only one checker, the roll 2-1 can bear off both
        var open = boardService.GetUniqueLegalMoveSequences(board, true, [1], TestContext.Current.CancellationToken);
        var finishing = Assert.Single(
            boardService.GetUniqueLegalMoveSequences(board, true, [2, 1], TestContext.Current.CancellationToken),
            sequence => sequence.Moves.Count == 2 && sequence.Moves.All(move => move.From >= 22 && move.To < 0));
        Assert.Equal(2, open.Length);
        MoveSequenceModel[] candidates = [open[0], finishing, open[1]];
        var neural = new DeterministicNeuralService(GameModus.Backgammon, maxBatchSize: 1);
        var service = new DefaultFeatureEvalService(neural, GameModus.Backgammon);

        var result = (await service.GetCandidatesByEvalAsync(new FeatureEvalOptions
        {
            Candidates = candidates,
            IsWhite = true,
            TurnNumber = 1,
            ContactWeights = EvalWeights.DefaultContactWeights,
            BotLevel = BotLevel.Hard,
        }, board, TestContext.Current.CancellationToken)).ToArray();

        Assert.Equal(2, neural.Predictions);
        Assert.Equal(2, neural.Batches);
        var terminal = Assert.Single(result, row => row.MoveSequence.Equals(finishing));
        Assert.Equal(1d, terminal.Equity);
        Assert.Equal(new[] { 1f, 0f, 0f, 0f, 0f }, terminal.Prediction);
        Assert.Same(terminal, result[0]);
        Assert.All(result.Skip(1), row => Assert.InRange(row.Equity, -1d, 1d));
        Assert.True(board.Equals(original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnePlyFailureInALaterBatchRestoresTheBoard(bool cancel)
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard();
        boardService.AddRollEventToHistory(board, true, [2, 3]);
        var original = board.DeepClone();
        var history = board.History.Events.ToArray();
        var moves = boardService.GetUniqueLegalMoveSequences(board, true, [2, 3], TestContext.Current.CancellationToken);
        var calls = 0;
        var neural = new Mock<INeuralEvalService>(MockBehavior.Strict);
        neural.SetupGet(service => service.MaxBatchSize).Returns(2);
        neural.Setup(service => service.ExtractFeatures(
                It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>(), It.IsAny<float[]?>()))
            .Returns((NormalizedEvalResultModel _, IBoardModel _, bool _, float[]? destination) => destination ?? [1f]);
        neural.Setup(service => service.PredictBatchAsync(It.IsAny<float[][]>(), It.IsAny<CancellationToken>()))
            .Returns(async (float[][] rows, CancellationToken _) =>
            {
                await Task.Yield();
                if (++calls < 2)
                {
                    return rows.Select(_ => new[] { 0.5f, 0f, 0f, 0f, 0f }).ToArray();
                }
                if (cancel)
                {
                    throw new OperationCanceledException(new CancellationToken(true));
                }
                throw new InvalidDataException("Expected inference failure.");
            });
        var service = new DefaultFeatureEvalService(neural.Object, GameModus.Backgammon);

        var error = await Record.ExceptionAsync(() => service.GetCandidatesByEvalAsync(new FeatureEvalOptions
        {
            Candidates = moves,
            IsWhite = true,
            TurnNumber = 1,
            ContactWeights = EvalWeights.DefaultContactWeights,
            BotLevel = BotLevel.Hard,
        }, board, TestContext.Current.CancellationToken));

        Assert.NotNull(error);
        Assert.Equal(cancel, error is OperationCanceledException);
        Assert.Equal(2, calls);
        Assert.True(board.Equals(original));
        Assert.Equal(history, board.History.Events.ToArray());
    }

    [Fact]
    public async Task TerminalCandidatesDoNotSubmitPredictions()
    {
        var boards = BoardServiceFactory.Create(GameModus.Backgammon);
        var fields = new int[24];
        fields[23] = -1;
        fields[0] = 15;
        var board = boards.CreateBoard(new BoardModelContract
        {
            Fields = fields, BearOffCountWhite = 14
        });
        var moves = boards.GetUniqueLegalMoveSequences(board, true, [1], TestContext.Current.CancellationToken);
        var neural = new DeterministicNeuralService(GameModus.Backgammon);
        var service = new DefaultFeatureEvalService(neural, GameModus.Backgammon);
        var options = new FeatureEvalOptions
        {
            Candidates = moves,
            IsWhite = true,
            TurnNumber = 1,
            ContactWeights = EvalWeights.DefaultContactWeights,
            BotLevel = BotLevel.Expert,
        };

        var result = (await service.GetCandidatesByEvalAsync(options, board, TestContext.Current.CancellationToken)).ToArray();

        Assert.NotEmpty(result);
        Assert.All(result, row => Assert.True(row.Equity > 0));
        Assert.Equal(0, neural.Predictions);
        Assert.Equal(-1, board.Fields[23]);
        Assert.Equal(14, board.BearOffCountWhite);
    }

    [Fact]
    public async Task NoLegalOpponentReplyScoresThePassPositionOnce()
    {
        var fields = new int[24];
        Array.Fill(fields, 2, 0, 6);
        var neural = new DeterministicNeuralService(GameModus.Backgammon);
        var eval = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(
            FeatureEvalServiceFactory.Create(GameModus.Backgammon, neural));

        var score = await eval.EvalBoardStateAsync(new FeatureEvalOptions
        {
            EvalBoardRequest = new EvalBoardRequestContract
            {
                TurnNumber = 0,
                Board = new BoardModelContract
                {
                    Fields = fields,
                    HomeBarCountWhite = 1,
                    BearOffCountWhite = 14,
                    BearOffCountBlack = 3
                },
                IsWhite = false,
                Modus = GameModus.Backgammon,
                BotLevel = BotLevel.Expert
            },
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = 0,
        }, TestContext.Current.CancellationToken);

        Assert.True(double.IsFinite(score.Equity));
        // all 21 rolls pass and share the unchanged position
        Assert.Equal(1, neural.Predictions);
        Assert.Equal(1, neural.Batches);
    }

    [Fact]
    public async Task MixedTerminalAndNeuralRepliesKeepTheirRollScores()
    {
        var fields = new int[24];
        fields[5] = 1;
        fields[23] = -1;
        var sizes = new List<int>();
        var neural = new Mock<INeuralEvalService>(MockBehavior.Strict);
        neural.SetupGet(service => service.MaxBatchSize).Returns(4);
        neural.Setup(service => service.ExtractFeatures(
                It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>()))
            .Returns((NormalizedEvalResultModel _, IBoardModel board, bool isWhite) => Extract(board, isWhite, null));
        neural.Setup(service => service.ExtractFeatures(
                It.IsAny<NormalizedEvalResultModel>(), It.IsAny<IBoardModel>(), It.IsAny<bool>(), It.IsAny<float[]?>()))
            .Returns((NormalizedEvalResultModel _, IBoardModel board, bool isWhite, float[]? destination) => Extract(board, isWhite, destination));
        static float[] Extract(IBoardModel board, bool isWhite, float[]? destination)
        {
            Assert.False(isWhite);
            Assert.Equal(14, board.BearOffCountBlack);
            destination ??= new float[1];
            Assert.Single(destination);
            destination[0] = 0;
            return destination;
        }
        neural.Setup(service => service.PredictBatchAsync(It.IsAny<float[][]>(), It.IsAny<CancellationToken>()))
            .Returns(async (float[][] rows, CancellationToken _) =>
            {
                sizes.Add(rows.Length);
                await Task.Yield();
                return rows.Select(_ => new[] { 0.5f, 0f, 0f, 0f, 0f }).ToArray();
            });
        var eval = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(
            FeatureEvalServiceFactory.Create(GameModus.Backgammon, neural.Object));

        var score = await eval.EvalBoardStateAsync(new FeatureEvalOptions
        {
            EvalBoardRequest = new EvalBoardRequestContract
            {
                TurnNumber = 0,
                Board = new BoardModelContract
                {
                    Fields = fields, BearOffCountWhite = 14, BearOffCountBlack = 14
                },
                IsWhite = true, Modus = GameModus.Backgammon, BotLevel = BotLevel.Expert
            },
            ContactWeights = EvalWeights.DefaultContactWeights,
            TurnNumber = 0,
        }, TestContext.Current.CancellationToken);

        // Only 11, 12, 13, 14 and 23 fail to bear off: nine of 36 equally likely rolls.
        // Their neural equity is zero; all other rolls win a single for the opponent.
        Assert.Equal(-27d / 36d, score.Equity, 12);
        // the bear-off rolls share one terminal position; the five other rolls reach three distinct positions
        Assert.Equal(new[] { 3 }, sizes);
        Assert.Equal(1, fields[5]);
        Assert.Equal(-1, fields[23]);
    }

    [Fact]
    public async Task BatchScorerFailureRestoresWorkingBoardAndInputAfterAwait()
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard();
        var original = board.DeepClone();
        var scoredRows = 0;
        IBoardModel? working = null;
        var evaluator = new TwoPlySearchEvaluator(boardService, position => working = position.DeepClone(), maxBatchSize: 4);

        await Assert.ThrowsAsync<InvalidDataException>(() => evaluator.EvaluateAsync(board, true,
            (_, _) => new PreparedPosition([0f]),
            async positions =>
            {
                scoredRows += positions.Count;
                await Task.Yield();
                throw new InvalidDataException("Expected scorer failure.");
            }, TestContext.Current.CancellationToken));

        Assert.Equal(4, scoredRows);
        Assert.NotNull(working);
        Assert.True(working.Equals(original));
        Assert.Empty(working.History.Events);
        Assert.True(board.Equals(original));
        Assert.Empty(board.History.Events);
    }

    [Fact]
    public async Task BatchResultCountMismatchIsAnErrorAndRestoresBoards()
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard();
        var original = board.DeepClone();
        var evaluator = new TwoPlySearchEvaluator(boardService);
        await Assert.ThrowsAsync<InvalidDataException>(() => evaluator.EvaluateAsync(board, true,
            (_, _) => new PreparedPosition([0f]),
            _ => Task.FromResult(Array.Empty<EvalResult>()),
            TestContext.Current.CancellationToken));
        Assert.True(board.Equals(original));
    }

    [Theory]
    [InlineData("hit", true)]
    [InlineData("bar", true)]
    [InlineData("bearoff", true)]
    [InlineData("pins", true)]
    [InlineData("pins", false)]
    public async Task PreparedRepliesPreserveSpecialBoardState(string scenario, bool rootIsWhite)
    {
        var modus = scenario == "pins" ? GameModus.Plakoto : GameModus.Backgammon;
        var boards = BoardServiceFactory.Create(modus);
        var fields = new int[24];
        var contract = new BoardModelContract { Fields = fields, DoublingCubeValue = 2 };
        switch (scenario)
        {
            case "hit": fields[0] = -14; fields[22] = -1; fields[23] = 15; break;
            case "bar":
                fields[0] = -4; fields[23] = -1; fields[10] = 14;
                for (var index = 18; index < 23; index++) fields[index] = -2;
                contract.HomeBarCountBlack = 1;
                break;
            case "bearoff": fields[5] = 15; fields[23] = -15; break;
            case "pins":
                fields[6] = -2; fields[8] = 1; fields[12] = 2;
                contract.PinnedFields = new int[24]; contract.PinnedFields[12] = -1;
                contract.BearOffCountWhite = contract.BearOffCountBlack = 12;
                break;
        }
        var board = boards.CreateBoard(contract);
        boards.AddRollEventToHistory(board, true, [2, 3]);
        var original = Snapshot(board);
        // each distinct reply position is prepared once, on the board of its first occurrence
        var seenPositions = new HashSet<string>();
        var expected = ReferenceReplies(boards, board, !rootIsWhite)
            .Where(entry => seenPositions.Add(JsonConvert.SerializeObject(entry.Reply.ToContract(false))))
            .Select(entry => Position(entry.Reply))
            .ToList();
        var actual = new List<string>();
        IBoardModel? working = null;
        var evaluator = new TwoPlySearchEvaluator(boards, position => working = position.DeepClone(), 4);
        await evaluator.EvaluateAsync(board, rootIsWhite, (position, _) =>
        {
            actual.Add(Position(position));
            return new PreparedPosition([0]);
        }, async positions =>
        {
            await Task.Yield();
            Assert.Equal(original, Snapshot(working!));
            return new EvalResult[positions.Count];
        }, TestContext.Current.CancellationToken);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.Equal(original, Snapshot(board));

        // replies are applied without history, so they are compared by their position; the boards the search works on
        // must keep their history
        static string Position(IBoardModel position) => JsonConvert.SerializeObject(position.ToContract(false));

        static string Snapshot(IBoardModel position) => JsonConvert.SerializeObject(new
        {
            Board = position.ToContract(false), History = position.History
        });
    }

    /// <summary>
    /// Plays a few deterministic opening turns, so that every modus offers several candidates and history features.
    /// </summary>
    internal static void PlayOpening(IBoardService boardService, IBoardModel board)
    {
        int[][] rolls = [[6, 5], [4, 2], [3, 1], [5, 3], [6, 4], [2, 1]];
        for (var turn = 0; turn < rolls.Length; turn++)
        {
            var isWhite = turn % 2 == 0;
            boardService.AddRollEventToHistory(board, isWhite, rolls[turn]);
            var sequences = boardService.GetUniqueLegalMoveSequences(board, isWhite, rolls[turn], TestContext.Current.CancellationToken);
            if (sequences.Length == 0)
            {
                continue;
            }

            foreach (var move in sequences[sequences.Length / 2].Moves)
            {
                boardService.MoveCheckerTo(board, move.From, move.To, isWhite);
            }
        }
    }

    /// <summary>
    /// Gets the legal candidates of the first roll that offers more than four of them.
    /// </summary>
    internal static MoveSequenceModel[] CandidatesForSeveralBatches(IBoardService boardService, IBoardModel board, bool isWhite)
    {
        int[][] rolls = [[2, 3], [6, 5], [4, 1], [3, 3], [6, 2]];
        return rolls
            .Select(roll => boardService.GetUniqueLegalMoveSequences(board, isWhite, roll, TestContext.Current.CancellationToken))
            .First(sequences => sequences.Length > 4);
    }

    /// <summary>
    /// Applies every opponent reply to its own cloned board, or yields the root board for a pass.
    /// </summary>
    private static List<(int RollIndex, IBoardModel Reply)> ReferenceReplies(IBoardService boardService, IBoardModel board, bool opponentIsWhite)
    {
        var replies = new List<(int RollIndex, IBoardModel Reply)>();
        var rollIndex = 0;
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++, rollIndex++)
            {
                int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                var sequences = boardService.GetUniqueLegalMoveSequences(board, opponentIsWhite, rolls, TestContext.Current.CancellationToken);
                if (sequences.Length == 0)
                {
                    replies.Add((rollIndex, board));
                    continue;
                }

                foreach (var sequence in sequences)
                {
                    var reply = board.DeepClone();
                    foreach (var move in sequence.Moves)
                    {
                        boardService.MoveCheckerTo(reply, move.From, move.To, opponentIsWhite);
                    }
                    replies.Add((rollIndex, reply));
                }
            }
        }

        return replies;
    }

    private static double WeightedReplyAverage(double[] bestByRoll)
    {
        var expected = 0d;
        var rollIndex = 0;
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++)
            {
                var weight = die1 == die2 ? 1d : 2d;
                expected -= weight * bestByRoll[rollIndex++] / 36d;
            }
        }

        return expected;
    }

    private sealed class DeterministicNeuralService(GameModus modus, int maxBatchSize = 4) : INeuralEvalService
    {
        private readonly IFeatureVectorExtractor _extractor = FeatureVectorExtractorFactory.Create(modus);
        public int Predictions { get; private set; }
        public int Batches { get; private set; }
        public int LargestBatch { get; private set; }
        public int MaxBatchSize => maxBatchSize;
        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite) =>
            _extractor.Extract(model, board, isWhite);

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination)
        {
            destination ??= new float[_extractor.FeatureCount];
            _extractor.Extract(model, board, isWhite, destination);
            return destination;
        }

        public Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken)
        {
            Predictions++;
            return Task.FromResult(Predict(ExtractFeatures(model, board, isWhite)));
        }

        public async Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            Assert.InRange(features.Length, 1, MaxBatchSize);
            LargestBatch = Math.Max(LargestBatch, features.Length);
            Batches++;
            Predictions += features.Length;
            await Task.Yield();
            return features.Select(Predict).ToArray();
        }

        private static float[] Predict(float[] features)
        {
            var value = (float)(0.5 + Math.Tanh(features.Sum(value => (double)value) / 100) / 4);
            return [value, 0f, 0f, 0f, 0f];
        }
    }
}
