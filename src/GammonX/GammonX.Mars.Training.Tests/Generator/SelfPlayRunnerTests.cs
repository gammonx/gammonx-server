using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

using GammonX.Mars.Training.Generator;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Moq;

namespace GammonX.Mars.Training.Tests.Generator;

public sealed class SelfPlayRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContinuationReplaysForcedPassAndScoresForOriginalMover(bool nextIsWhite)
    {
        // The next player's last checker is on the bar. Its one-point entry is blocked by
        // the original mover's last four checkers, which can all bear off on double ones.
        var contract = new BoardModelContract
        {
            Fields = new int[24],
            HomeBarCountWhite = nextIsWhite ? 1 : 0,
            HomeBarCountBlack = nextIsWhite ? 0 : 1,
            BearOffCountWhite = nextIsWhite ? 14 : 11,
            BearOffCountBlack = nextIsWhite ? 11 : 14
        };
        contract.Fields[nextIsWhite ? 0 : 23] = nextIsWhite ? 4 : -4;
        var service = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = service.CreateBoard(contract);
        var fields = board.Fields.ToArray();
        var weights = EvalWeights.GetContactWeights(board.Modus);
        var model = new SelfPlayEntry(new ConstantNeuralEvalService(0.5f), BotLevel.Hard);
        var dice = new Mock<IDiceService>(MockBehavior.Strict);
        dice.Setup(d => d.Roll(2, 6)).Returns(() => new[] { 1, 1 });

        var first = await SelfPlayRunner.RunContinuationAsync(board, nextIsWhite, 248, dice.Object, model, weights);
        var replay = await SelfPlayRunner.RunContinuationAsync(board, nextIsWhite, 248, dice.Object, model, weights);

        Assert.Equal((GameResult.Single, 250), first);
        Assert.Equal(first, replay);
        dice.Verify(d => d.Roll(2, 6), Times.Exactly(4));
        Assert.Equal(fields, board.Fields);
        Assert.Equal(contract.BearOffCountWhite, board.BearOffCountWhite);
        Assert.Equal(contract.BearOffCountBlack, board.BearOffCountBlack);
        var bars = Assert.IsAssignableFrom<IHomeBarModel>(board);
        Assert.Equal(contract.HomeBarCountWhite, bars.HomeBarCountWhite);
        Assert.Equal(contract.HomeBarCountBlack, bars.HomeBarCountBlack);
        Assert.Empty(board.History.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContinuationScoresOpponentBearoffAsLoss(bool nextIsWhite)
    {
        var contract = new BoardModelContract
        {
            Fields = new int[24],
            BearOffCountWhite = 14,
            BearOffCountBlack = 14
        };
        contract.Fields[0] = 1;
        contract.Fields[23] = -1;
        var service = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = service.CreateBoard(contract);
        var weights = EvalWeights.GetContactWeights(board.Modus);
        var model = new SelfPlayEntry(new ConstantNeuralEvalService(0.5f), BotLevel.Hard);
        var dice = new Mock<IDiceService>();
        dice.Setup(d => d.Roll(2, 6)).Returns(new[] { 1, 2 });

        var result = await SelfPlayRunner.RunContinuationAsync(board, nextIsWhite, 37, dice.Object, model, weights);

        Assert.Equal((GameResult.LostSingle, 38), result);
        dice.Verify(d => d.Roll(2, 6), Times.Once);
    }

    [Fact]
    public async Task ContinuationReportsUnfinishedBoardAtTurnLimit()
    {
        var service = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = service.CreateBoard();
        var weights = EvalWeights.GetContactWeights(board.Modus);
        var evaluator = new ConstantNeuralEvalService(0.5f);
        var model = new SelfPlayEntry(evaluator, BotLevel.Hard);
        var dice = new Mock<IDiceService>();
        dice.Setup(d => d.Roll(2, 6)).Returns(new[] { 3, 1 });

        var result = await SelfPlayRunner.RunContinuationAsync(board, true, 249, dice.Object, model, weights);

        Assert.Equal((GameResult.Unknown, 250), result);
        Assert.True(evaluator.PredictionCount > 0);
        dice.Verify(d => d.Roll(2, 6), Times.Once);
        Assert.Empty(board.History.Events);
    }

    [Fact]
    public async Task SelectiveTwoPlyReranksOnlyAmbiguousTopCandidates()
    {
        var onePlyResults = CreateRankedResults(0.50d, 0.49d, 0.20d, 0.10d);
        var twoPlyResults = new FinalEvalResultModels
        {
            new(0.60d, null, onePlyResults[1].MoveSequence, onePlyResults[1].EvalResult),
            new(0.40d, null, onePlyResults[0].MoveSequence, onePlyResults[0].EvalResult),
            new(0.30d, null, onePlyResults[2].MoveSequence, onePlyResults[2].EvalResult)
        };
        var evalService = new Mock<IFeatureEvalService>();
        evalService
            .Setup(service => service.EvalMoveSequenceCandidatesAsync(
                It.Is<FeatureEvalOptions>(options =>
                    options.BoardContract != null &&
                    options.IsWhite == true &&
                    options.Candidates != null && options.Candidates.Count == 3 &&
                    options.ContactWeights != null &&
                    options.TurnNumber == 4 &&
                    options.BotLevel == BotLevel.Expert), TestContext.Current.CancellationToken))
            .ReturnsAsync(twoPlyResults);

        var result = await SelfPlayRunner.ApplySelectiveTwoPlyAsync(
            evalService.Object,
            new BoardModelContract { Fields = new int[24] },
            true,
            onePlyResults,
            EvalWeights.GetContactWeights(GameModus.Backgammon),
            new SelectiveTwoPlyOptions
            {
                Enabled = true,
                MaximumOnePlyGap = 0.02d,
                MaximumCandidates = 3,
                FullSearchAuditProbability = 0f
            },
            0.5f,
            Guid.NewGuid(),
            GameModus.Backgammon,
            4,
            false,
            TestContext.Current.CancellationToken);

        Assert.Equal(4, result.Results.Count);
        Assert.Equal(twoPlyResults, result.Results.Take(3));
        Assert.Same(onePlyResults[3], result.Results[3]);
        Assert.Equal(SelectiveTwoPlyReason.Ambiguous, result.Decision.Reason);
        Assert.Equal(3, result.Decision.EvaluatedCandidateCount);
        Assert.Equal(3, result.Decision.SelectiveCandidateLimit);
        Assert.Equal(0.01d, result.Decision.OnePlyScoreGap!.Value, 10);
        Assert.Equal(0.20d, result.Decision.TwoPlyScoreGap!.Value, 10);
        Assert.True(result.Decision.BestMoveChanged);
        Assert.Equal(2, result.Decision.TwoPlyBestOnePlyRank);
        evalService.VerifyAll();
    }

    [Fact]
    public async Task SelectiveTwoPlySkipsClearPosition()
    {
        var onePlyResults = CreateRankedResults(0.50d, 0.40d);
        var evalService = new Mock<IFeatureEvalService>();

        var result = await SelfPlayRunner.ApplySelectiveTwoPlyAsync(
            evalService.Object,
            new BoardModelContract { Fields = new int[24] },
            true,
            onePlyResults,
            EvalWeights.GetContactWeights(GameModus.Backgammon),
            new SelectiveTwoPlyOptions
            {
                Enabled = true,
                MaximumOnePlyGap = 0.02d,
                MaximumCandidates = 3,
                FullSearchAuditProbability = 0f
            },
            0.5f,
            Guid.NewGuid(),
            GameModus.Backgammon,
            4,
            false,
            TestContext.Current.CancellationToken);

        Assert.Same(onePlyResults, result.Results);
        Assert.Equal(SelectiveTwoPlyReason.GapTooLarge, result.Decision.Reason);
        Assert.Equal(0, result.Decision.EvaluatedCandidateCount);
        Assert.Null(result.Decision.TwoPlyBestScore);
        evalService.Verify(
            service => service.EvalMoveSequenceCandidatesAsync(
                It.IsAny<FeatureEvalOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectiveTwoPlyAuditRecordsWinnerOutsideConfiguredCandidateLimit()
    {
        var onePlyResults = CreateRankedResults(0.50d, 0.40d, 0.30d, 0.20d, 0.10d);
        var twoPlyResults = new FinalEvalResultModels
        {
            new(0.80d, null, onePlyResults[3].MoveSequence, onePlyResults[3].EvalResult),
            new(0.70d, null, onePlyResults[0].MoveSequence, onePlyResults[0].EvalResult),
            new(0.60d, null, onePlyResults[1].MoveSequence, onePlyResults[1].EvalResult),
            new(0.50d, null, onePlyResults[2].MoveSequence, onePlyResults[2].EvalResult),
            new(0.40d, null, onePlyResults[4].MoveSequence, onePlyResults[4].EvalResult)
        };
        var evalService = new Mock<IFeatureEvalService>();
        evalService
            .Setup(service => service.EvalMoveSequenceCandidatesAsync(
                It.Is<FeatureEvalOptions>(options =>
                    options.BoardContract != null &&
                    options.IsWhite == true &&
                    options.Candidates != null && options.Candidates.Count == 5 &&
                    options.ContactWeights != null &&
                    options.TurnNumber == 4 &&
                    options.BotLevel == BotLevel.Expert), TestContext.Current.CancellationToken))
            .ReturnsAsync(twoPlyResults);

        var result = await SelfPlayRunner.ApplySelectiveTwoPlyAsync(
            evalService.Object,
            new BoardModelContract { Fields = new int[24] },
            true,
            onePlyResults,
            EvalWeights.GetContactWeights(GameModus.Backgammon),
            new SelectiveTwoPlyOptions
            {
                Enabled = true,
                MaximumOnePlyGap = 0.02d,
                MaximumCandidates = 3,
                FullSearchAuditProbability = 1f
            },
            0.5f,
            Guid.NewGuid(),
            GameModus.Backgammon,
            4,
            false,
            TestContext.Current.CancellationToken);

        Assert.Same(twoPlyResults, result.Results);
        Assert.Equal(SelectiveTwoPlyReason.Audit, result.Decision.Reason);
        Assert.Equal(3, result.Decision.SelectiveCandidateLimit);
        Assert.Equal(4, result.Decision.TwoPlyBestOnePlyRank);
        Assert.True(result.Decision.BestMoveChanged);
        evalService.VerifyAll();
    }

    [Fact]
    public void AllLegalExplorationUsesUniqueResultingBoards()
    {
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard();
        var rolls = new[] { 1, 2 };

        var rawMoves = boardService.GetLegalMoveSequences(board, true, rolls);
        var explorationMoves = SelfPlayRunner.GetAllLegalExplorationMoves(
            boardService,
            board,
            true,
            rolls,
            TestContext.Current.CancellationToken);
        var uniqueMoves = boardService.GetUniqueLegalMoveSequences(board, true, rolls, TestContext.Current.CancellationToken);

        Assert.True(rawMoves.Length > uniqueMoves.Length);
        Assert.Equal(uniqueMoves, explorationMoves);
    }

    [Fact]
    public void ConstructorRejectsModelBWithoutEvaluationService()
    {
        const GameModus modus = GameModus.Backgammon;
        var modelA = new ConstantNeuralEvalService(0.25f);
        var recorder = new SelfPlayRecorder(
            FeatureVectorExtractorFactory.Create(modus),
            modelA);

        var exception = Assert.Throws<ArgumentException>(() => new SelfPlayRunner(
            recorder,
            modus,
            new SelfPlayEntry(modelA, BotLevel.Hard),
            new SelfPlayEntry(null, BotLevel.Hard)));

        Assert.Equal("entryB", exception.ParamName);
    }

    [Fact]
    public void ConstructorRejectsSelectiveSearchWithoutNeuralModel()
    {
        const GameModus modus = GameModus.Backgammon;
        var recorder = new SelfPlayRecorder(
            FeatureVectorExtractorFactory.Create(modus),
            null);

        var exception = Assert.Throws<ArgumentException>(() => new SelfPlayRunner(
            recorder,
            modus,
            new SelfPlayEntry(null, BotLevel.Hard),
            selectiveTwoPlyOptions: new SelectiveTwoPlyOptions { Enabled = true }));

        Assert.Equal("selectiveTwoPlyOptions", exception.ParamName);
    }

    [Fact]
    public void ConstructorRejectsSelectiveSearchAfterFullTwoPlyRanking()
    {
        const GameModus modus = GameModus.Backgammon;
        var model = new ConstantNeuralEvalService(0.25f);
        var recorder = new SelfPlayRecorder(
            FeatureVectorExtractorFactory.Create(modus),
            model);

        var exception = Assert.Throws<ArgumentException>(() => new SelfPlayRunner(
            recorder,
            modus,
            new SelfPlayEntry(model, BotLevel.Expert),
            selectiveTwoPlyOptions: new SelectiveTwoPlyOptions { Enabled = true }));

        Assert.Equal("selectiveTwoPlyOptions", exception.ParamName);
    }

    [Fact]
    public async Task SingleModelRunCollectsExplorationDecisionsForBothPlayers()
    {
        const GameModus modus = GameModus.Backgammon;
        var model = new ConstantNeuralEvalService(0.25f);
        var recorder = new SelfPlayRecorder(
            FeatureVectorExtractorFactory.Create(modus),
            model);
        var options = new ExplorationOptions
        {
            CollectScoreGapDiagnostics = true,
            EarlyRankedExplorationProbability = 0f,
            LateRankedExplorationProbability = 0f,
            AllLegalExplorationProbability = 0f
        };
        var runner = new SelfPlayRunner(
            recorder,
            modus,
            new SelfPlayEntry(model, BotLevel.Hard),
            explorationOptions: options);

        var result = await runner.RunAsync(EvalWeights.GetContactWeights(modus), modelAIsWhite: true,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result.Trajectory);
        Assert.Contains(result.ExplorationDecisions!, decision =>
            result.Trajectory!.Positions[decision.TurnIndex - 1].IsWhite);
        Assert.Contains(result.ExplorationDecisions!, decision =>
            !result.Trajectory!.Positions[decision.TurnIndex - 1].IsWhite);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DualModelRunUsesModelAForRecordingAndDiagnostics(bool modelAIsWhite)
    {
        const GameModus modus = GameModus.Backgammon;
        var modelA = new ConstantNeuralEvalService(0.25f);
        var modelB = new ConstantNeuralEvalService(0.75f);
        var recorder = new SelfPlayRecorder(
            FeatureVectorExtractorFactory.Create(modus),
            modelA);
        var options = new ExplorationOptions
        {
            CollectScoreGapDiagnostics = true,
            EarlyRankedExplorationProbability = 0f,
            LateRankedExplorationProbability = 0f,
            AllLegalExplorationProbability = 0f
        };

        var entryA = new SelfPlayEntry(modelA, BotLevel.Hard);
        var entryB = new SelfPlayEntry(modelB, BotLevel.Hard);

        var runner = new SelfPlayRunner(recorder, modus, entryA, entryB, options);

        var result = await runner.RunAsync(EvalWeights.GetContactWeights(modus), modelAIsWhite, TestContext.Current.CancellationToken);

        Assert.NotNull(result.Trajectory);
        Assert.NotEmpty(result.Samples);
        Assert.Equal(result.Samples.Count, result.Trajectory!.Positions.Count);
        Assert.True(modelA.PredictionCount > 0);
        Assert.True(modelB.PredictionCount > 0);
        Assert.NotNull(result.ConstraintMetrics);
        Assert.Equal(result.Trajectory.Positions.Count, result.ConstraintMetrics!.RowCount);
        Assert.NotNull(result.PredictionVariance);
        Assert.NotEmpty(result.ExplorationDecisions!);

        Assert.All(
            result.Trajectory.Positions.Where(position => !position.IsTerminal),
            position => Assert.Equal(0.25f, position.Prediction[0]));

        Assert.All(
            result.ExplorationDecisions!,
            decision => Assert.Equal(
                modelAIsWhite,
                result.Trajectory.Positions[decision.TurnIndex - 1].IsWhite));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task SelectiveSearchPredictionsAssistTdForModelAMoves(bool dualModel, bool modelAIsWhite)
    {
        const GameModus modus = GameModus.Backgammon;
        var modelA = new ConstantNeuralEvalService(0.25f);
        var modelB = new ConstantNeuralEvalService(0.75f);
        var recorder = new SelfPlayRecorder(FeatureVectorExtractorFactory.Create(modus), modelA, lambda: 0.7f);
        var runner = new SelfPlayRunner(recorder, modus, new SelfPlayEntry(modelA, BotLevel.Hard),
            dualModel ? new SelfPlayEntry(modelB, BotLevel.Hard) : null,
            new ExplorationOptions
            {
                EarlyRankedExplorationProbability = 0f,
                LateRankedExplorationProbability = 0f,
                AllLegalExplorationProbability = 0f
            }, new SelectiveTwoPlyOptions
            {
                Enabled = true, MaximumCandidates = 2, MaximumOnePlyGap = 10f,
                FullSearchAuditProbability = 0f
            });
        var result = await runner.RunAsync(EvalWeights.GetContactWeights(modus), modelAIsWhite, TestContext.Current.CancellationToken);
        Assert.NotNull(result.Trajectory);
        var positions = result.Trajectory.Positions;
        var searched = positions.Where(position => Math.Abs(position.Prediction[0] - 0.25f) > 1e-5f && !position.IsTerminal).ToArray();
        Assert.NotEmpty(searched);
        if (dualModel)
            Assert.All(searched, position => Assert.Equal(modelAIsWhite, position.IsWhite));
        else
            Assert.Equal(2, searched.Select(position => position.IsWhite).Distinct().Count());
        var td = ForwardViewTdCalculator.Calculate(result.Trajectory, 0.7f);
        if (dualModel)
            Assert.All(positions.Where(position => position.IsWhite != modelAIsWhite),
                position => Assert.Equal(0.25f, position.Prediction[0]));
        var rawTrajectory = result.Trajectory with
        {
            Positions = positions.Select(position => position with
            {
                Prediction = [0.25f, 0.1f, 0.05f, 0.1f, 0.05f]
            }).ToArray()
        };
        var control = ForwardViewTdCalculator.Calculate(rawTrajectory, 0.7f);
        for (var index = 0; index < positions.Count; index++)
            Assert.Equal(td[index], result.Samples[index].Label);
        Assert.Contains(Enumerable.Range(0, positions.Count), index =>
            Math.Abs(result.Samples[index].Label[0] - control[index][0]) > 1e-5f);
    }

    private sealed class ConstantNeuralEvalService : INeuralEvalService
    {
        private readonly float _pWin;

        public ConstantNeuralEvalService(float pWin)
        {
            _pWin = pWin;
        }

        public int PredictionCount { get; private set; }

        public int MaxBatchSize => 32;

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite) =>
            ExtractFeatures(model, board, isWhite, null);

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination)
        {
            destination ??= new float[1];
            Assert.Single(destination);
            destination[0] = _pWin;
            return destination;
        }

        public Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            PredictionCount += features.Length;
            return Task.FromResult(features.Select(row => new[] { row[0], 0.1f, 0.05f, 0.1f, 0.05f }).ToArray());
        }

        public Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken)
        {
            PredictionCount++;
            return Task.FromResult(new [] { _pWin, 0.1f, 0.05f, 0.1f, 0.05f });
        }
    }

    private static FinalEvalResultModels CreateRankedResults(params double[] scores)
    {
        return new FinalEvalResultModels(scores.Select((score, index) =>
        {
            var moveSequence = new MoveSequenceModel();
            moveSequence.Moves.Add(new MoveModel(index, index + 1));
            return new FinalEvalResultModel(score, null, moveSequence, new NormalizedEvalResultModel());
        }));
    }
}
