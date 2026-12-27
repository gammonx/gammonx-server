using GammonX.Engine.Analysis;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Analysis;

/// <summary>
/// Grades the replayed decisions of a game against the Mars evaluation and measures the luck of every roll.
/// </summary>
/// <remarks>
/// The definitions (equity basis, classes, error rate, luck) are documented in <c>docs/match-analysis.md</c>.
/// </remarks>
public sealed class GameAnalyzer
{
    private readonly Func<GameModus, IFeatureEvalService> _evalServices;
    private readonly AnalysisOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="GameAnalyzer"/> class.
    /// </summary>
    /// <param name="evalServices">Resolves the evaluation service of a game modus.</param>
    /// <param name="options">The analysis settings.</param>
    public GameAnalyzer(Func<GameModus, IFeatureEvalService> evalServices, AnalysisOptions options)
    {
        ArgumentNullException.ThrowIfNull(evalServices);
        ArgumentNullException.ThrowIfNull(options);

        _evalServices = evalServices;
        _options = options;
    }

    /// <summary>
    /// Gets the analysis version of every game modus this analyzer grades; see <see cref="AnalysisOptions.CreateVersion()"/>.
    /// </summary>
    public string Version => _options.CreateVersion();

    /// <summary>
    /// Analyses every decision of a replayed game.
    /// </summary>
    /// <param name="game">The replayed game.</param>
    /// <param name="cancellationToken">Cancels the analysis.</param>
    /// <returns>The graded decisions and the summary of both players.</returns>
    /// <exception cref="InvalidDataException">A played move is not among the legal candidates.</exception>
    public async Task<GameAnalysis> AnalyzeAsync(GameReplay game, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);

        var run = new AnalysisRun(game, _evalServices(game.Modus), _options);

        // cube decisions of cash games are not analysed: the bot plays the cash cube as a one-point match
        var decisions = game.Decisions
            .Where(decision => decision is CheckerDecisionRecord || decision.Score != null)
            .ToArray();
        var analyses = new DecisionAnalysis[decisions.Length];

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, _options.MaxDegreeOfParallelism),
            CancellationToken = cancellationToken,
        };
        await Parallel.ForEachAsync(Enumerable.Range(0, decisions.Length), parallelOptions, async (index, token) =>
        {
            analyses[index] = decisions[index] switch
            {
                CheckerDecisionRecord checker => await run.AnalyzeCheckerAsync(checker, token),
                CubeDecisionRecord cube => await run.AnalyzeCubeAsync(cube, token),
                _ => throw new InvalidOperationException($"Unknown decision type '{decisions[index].GetType().Name}'."),
            };
        });

        var white = Summarize(analyses, game.WhitePlayerId, game.BlackPlayerId, game.Context.MatchLength != null);
        var black = Summarize(analyses, game.BlackPlayerId, game.WhitePlayerId, game.Context.MatchLength != null);
        white.Points = game.WinnerId == game.WhitePlayerId ? game.Points : 0;
        black.Points = game.WinnerId == game.BlackPlayerId ? game.Points : 0;

        return new GameAnalysis
        {
            GameId = game.GameId,
            Modus = game.Modus,
            Version = _options.CreateVersion(game.Modus),
            Decisions = analyses,
            White = white,
            Black = black,
        };
    }

    private static PlayerAnalysisSummaryContract Summarize(DecisionAnalysis[] analyses, Guid playerId, Guid opponentId, bool isMatchPlay)
    {
        var summary = new PlayerAnalysisSummaryContract
        {
            PlayerId = playerId,
            MwcLoss = isMatchPlay ? 0d : null,
        };

        foreach (var analysis in analyses)
        {
            if (analysis is CheckerDecisionAnalysis checker && checker.Record.PlayerId == opponentId)
            {
                summary.OpponentLuck += checker.Luck;
            }

            if (analysis.Record.PlayerId != playerId)
            {
                continue;
            }

            if (analysis is CheckerDecisionAnalysis playerChecker)
            {
                summary.Luck += playerChecker.Luck;
            }

            if (!analysis.IsCounted)
            {
                continue;
            }

            if (analysis is CheckerDecisionAnalysis)
            {
                summary.Checker.Add(analysis.Class!.Value);
                summary.CheckerEquityLoss += analysis.Loss;
            }
            else
            {
                summary.Cube.Add(analysis.Class!.Value);
                summary.CubeEquityLoss += analysis.Loss;
            }

            summary.MwcLoss += analysis.MwcLoss;
        }

        return summary;
    }

    /// <summary>
    /// Holds the per-game state of one analysis.
    /// </summary>
    private sealed class AnalysisRun
    {
        private readonly GameReplay _game;
        private readonly IFeatureEvalService _evalService;
        private readonly IBoardService _boardService;
        private readonly ContactWeightModel _contactWeights;
        private readonly DecisionThresholds _thresholds;
        private readonly AnalysisOptions _options;

        public AnalysisRun(GameReplay game, IFeatureEvalService evalService, AnalysisOptions options)
        {
            _game = game;
            _evalService = evalService;
            _boardService = BoardServiceFactory.Create(game.Modus);
            _contactWeights = EvalWeights.GetContactWeights(game.Modus);
            _thresholds = options.GetThresholds(game.Modus);
            _options = options;
        }

        public async Task<CheckerDecisionAnalysis> AnalyzeCheckerAsync(CheckerDecisionRecord decision, CancellationToken cancellationToken)
        {
            var luck = await CalculateLuckAsync(decision, cancellationToken);

            if (decision.IsForced)
            {
                return new CheckerDecisionAnalysis
                {
                    Decision = decision,
                    IsCounted = false,
                    Class = null,
                    Loss = 0d,
                    MwcLoss = null,
                    Luck = luck,
                    Candidates = [],
                };
            }

            var board = _boardService.CreateBoard(decision.Board);
            var candidates = _boardService.GetUniqueLegalMoveSequences(board, decision.IsWhite, decision.Dice, cancellationToken);
            var played = FindPlayedCandidate(decision, candidates);

            var referenceLevel = _options.ReferenceDepth == SearchDepth.TwoPly ? BotLevel.Expert : BotLevel.Hard;
            var ranked = await EvaluateAsync(decision, candidates, referenceLevel, cancellationToken);

            var bestValue = Value(ranked[0], decision);
            var playedValue = Value(ranked.Single(eval => ReferenceEquals(eval.MoveSequence, played)), decision);
            var rawLoss = bestValue - playedValue;
            var loss = ToEquityLoss(rawLoss, decision);

            var decisionClass = _thresholds.Classify(loss);
            var isBrilliant = decisionClass == DecisionClass.Best
                && await IsBrilliantAsync(decision, candidates, ranked, played, cancellationToken);

            return new CheckerDecisionAnalysis
            {
                Decision = decision,
                IsCounted = true,
                Class = isBrilliant ? DecisionClass.Brilliant : decisionClass,
                Loss = loss,
                MwcLoss = decision.Score != null ? rawLoss : null,
                Luck = luck,
                Candidates = SelectCandidates(ranked, played, bestValue, decision),
            };
        }

        public async Task<CubeDecisionAnalysis> AnalyzeCubeAsync(CubeDecisionRecord decision, CancellationToken cancellationToken)
        {
            var score = decision.Score ?? throw new InvalidOperationException("Cube decisions are only analysed in matches.");
            var request = new EvalCubeRequestContract
            {
                Modus = decision.Modus,
                IsWhite = decision.IsWhite,
                Board = decision.Board,
                PointsAwayPlayer = score.Player,
                PointsAwayOpp = score.Opponent,
                MatchLength = _game.Context.MatchLength ?? 0,
                BotLevel = BotLevel.Hard,
                TurnNumber = decision.TurnIndex,
            };
            var evaluation = await _evalService.EvalCubeAsync(new FeatureEvalOptions
            {
                EvalCubeRequest = request,
                IsWhite = decision.IsWhite,
                TurnNumber = decision.TurnIndex,
            }, cancellationToken);

            double playedValue;
            double alternativeValue;
            CubeAction playedAction;
            CubeAction alternativeAction;
            if (decision.IsResponse)
            {
                playedAction = decision.Action;
                alternativeAction = decision.Action == CubeAction.Take ? CubeAction.Pass : CubeAction.Take;
                playedValue = playedAction == CubeAction.Take ? evaluation.Take : evaluation.Pass;
                alternativeValue = playedAction == CubeAction.Take ? evaluation.Pass : evaluation.Take;
            }
            else
            {
                // after a double the opponent picks the response that is worst for the doubler
                var doubleValue = Math.Min(evaluation.DoubleTake, evaluation.DoublePass);
                playedAction = decision.Action;
                alternativeAction = decision.Action == CubeAction.Double ? CubeAction.NoDouble : CubeAction.Double;
                playedValue = playedAction == CubeAction.Double ? doubleValue : evaluation.NoDouble;
                alternativeValue = playedAction == CubeAction.Double ? evaluation.NoDouble : doubleValue;
            }

            var rawLoss = Math.Max(0d, alternativeValue - playedValue);
            var loss = ToEquityLoss(rawLoss, decision);
            var bestAction = alternativeValue > playedValue ? alternativeAction : playedAction;

            // a correct "no double" far away from doubling is not a decision; it would dilute the cube error rate
            var difference = ToEquityLoss(Math.Abs(alternativeValue - playedValue), decision);
            var isCounted = decision.Action != CubeAction.NoDouble || rawLoss > 0d || difference <= _thresholds.CloseCube;

            return new CubeDecisionAnalysis
            {
                Decision = decision,
                IsCounted = isCounted,
                Class = isCounted ? _thresholds.Classify(loss) : null,
                Loss = isCounted ? loss : 0d,
                MwcLoss = isCounted ? rawLoss : null,
                BestAction = bestAction,
                Evaluation = evaluation,
            };
        }

        private async Task<bool> IsBrilliantAsync(
            CheckerDecisionRecord decision,
            MoveSequenceModel[] candidates,
            FinalEvalResultModels ranked,
            MoveSequenceModel played,
            CancellationToken cancellationToken)
        {
            var isTwoPly = _options.ReferenceDepth == SearchDepth.TwoPly;
            if (!isTwoPly || ranked.Count < 2 || !ReferenceEquals(ranked[0].MoveSequence, played))
            {
                return false;
            }

            var lead = ToEquityLoss(Value(ranked[0], decision) - Value(ranked[1], decision), decision);
            if (lead < _thresholds.Brilliant)
            {
                return false;
            }

            // a brilliant move is one a shallow evaluation would have missed
            var onePly = await EvaluateAsync(decision, candidates, BotLevel.Hard, cancellationToken);
            return !ReferenceEquals(onePly[0].MoveSequence, played);
        }

        private async Task<double> CalculateLuckAsync(CheckerDecisionRecord decision, CancellationToken cancellationToken)
        {
            var board = _boardService.CreateBoard(decision.Board);
            var expected = 0d;
            var actual = double.NaN;

            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++)
                {
                    var rolls = die1 == die2 ? new[] { die1, die1, die1, die1 } : [die1, die2];
                    var sequences = _boardService.GetUniqueLegalMoveSequences(board, decision.IsWhite, rolls, cancellationToken);
                    // a roll without a legal move leaves the position unchanged
                    MoveSequenceModel[] candidates = sequences.Length == 0 ? [new MoveSequenceModel()] : sequences;
                    var ranked = await EvaluateAsync(decision, candidates, BotLevel.Hard, cancellationToken);
                    var value = Value(ranked[0], decision);

                    var weight = die1 == die2 ? 1d : 2d;
                    expected += weight * value / 36d;

                    if (IsRoll(decision.Dice, die1, die2))
                    {
                        actual = value;
                    }
                }
            }

            var luck = actual - expected;

            // money equity spans twice the range of match winning chances
            return decision.Score == null ? luck / 2d : luck;
        }

        private async Task<FinalEvalResultModels> EvaluateAsync(
            CheckerDecisionRecord decision,
            IReadOnlyList<MoveSequenceModel> candidates,
            BotLevel botLevel,
            CancellationToken cancellationToken)
        {
            return await _evalService.EvalMoveSequenceCandidatesAsync(new FeatureEvalOptions
            {
                BoardContract = decision.Board,
                Candidates = candidates,
                IsWhite = decision.IsWhite,
                TurnNumber = decision.TurnIndex,
                BotLevel = botLevel,
                ContactWeights = _contactWeights,
                PointsAwayPlayer = decision.Score?.Player,
                PointsAwayOpp = decision.Score?.Opponent,
            }, cancellationToken);
        }

        private MoveSequenceModel FindPlayedCandidate(CheckerDecisionRecord decision, MoveSequenceModel[] candidates)
        {
            var playedBoard = Apply(decision, decision.PlayedSequence);
            foreach (var candidate in candidates)
            {
                if (playedBoard.Equals(Apply(decision, candidate)))
                {
                    return candidate;
                }
            }

            throw new InvalidDataException($"The played move of turn {decision.TurnIndex} in game '{decision.GameId}' is not a legal candidate.");
        }

        private IBoardModel Apply(CheckerDecisionRecord decision, MoveSequenceModel sequence)
        {
            // a board created from a contract shares the contract's arrays, so the moves are applied to a snapshot
            var board = ((BoardBaseImpl)_boardService.CreateBoard(decision.Board)).CreatePositionSnapshot();
            foreach (var move in sequence.Moves)
            {
                _boardService.MoveCheckerTo(board, move.From, move.To, decision.IsWhite);
            }

            return board;
        }

        private List<CandidateAnalysis> SelectCandidates(FinalEvalResultModels ranked, MoveSequenceModel played, double bestValue, DecisionRecord decision)
        {
            var selected = new List<CandidateAnalysis>();
            for (var index = 0; index < ranked.Count; index++)
            {
                var eval = ranked[index];
                var isPlayed = ReferenceEquals(eval.MoveSequence, played);
                var isTop = index < _options.TopCandidateCount;
                if (!isTop && !isPlayed)
                {
                    continue;
                }

                var value = Value(eval, decision);
                selected.Add(new CandidateAnalysis
                {
                    Moves = eval.MoveSequence,
                    Value = value,
                    GameWinProbability = eval.Prediction is { } prediction
                        ? GameOutcomeConstraintValidator.Project(GameOutcomeModel.ToCanonical(prediction)).WinP
                        : null,
                    Loss = ToEquityLoss(bestValue - value, decision),
                    IsPlayed = isPlayed,
                });
            }

            return selected;
        }

        private static double Value(FinalEvalResultModel eval, DecisionRecord decision)
        {
            return decision.Score != null ? eval.MatchEquity!.Value : eval.Equity;
        }

        private static double ToEquityLoss(double rawLoss, DecisionRecord decision)
        {
            if (decision.Score is not AwayScore score)
            {
                return rawLoss;
            }

            // EMG normalizes a match winning chance difference by the swing of a single game at the current cube
            var win = MatchEquityCalculator.GetMET(score.Player - decision.CubeValue, score.Opponent);
            var lose = MatchEquityCalculator.GetMET(score.Player, score.Opponent - decision.CubeValue);
            var swing = win - lose;
            return swing > 0d ? 2d * rawLoss / swing : 2d * rawLoss;
        }

        private static bool IsRoll(int[] dice, int die1, int die2)
        {
            if (die1 == die2)
            {
                return dice.Length == 4 && dice[0] == die1;
            }

            return dice.Length == 2 && Math.Min(dice[0], dice[1]) == die1 && Math.Max(dice[0], dice[1]) == die2;
        }
    }
}
