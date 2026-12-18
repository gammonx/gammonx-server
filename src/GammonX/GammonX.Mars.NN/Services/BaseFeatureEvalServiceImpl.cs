using GammonX.Diagnostics.Engine;
using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Engine.Extensions;
using GammonX.Engine.Board;

using GammonX.Mars.NN.Models;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Services
{
    // <inheritdoc />
    public abstract class BaseFeatureEvalServiceImpl : IFeatureEvalService
    {
        // Bounds the rows of one inference request, so concurrent requests on the shared worker get fair turns
        // even when the worker allows larger batches; see docs/performance-eval-batching.md.
        internal const int MaxRequestBatchSize = 32;

        private readonly INeuralEvalService? _neuralEvalService;

        protected abstract IBoardService BoardService { get; }

        protected BaseFeatureEvalServiceImpl(INeuralEvalService? neuralEvalService)
        {
            _neuralEvalService = neuralEvalService;
        }

        // <inheritdoc />
        public async Task<CubeEvalResultModel> EvalCubeAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.EvalCubeRequest);
            ArgumentNullException.ThrowIfNull(options.IsWhite);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);

            if (_neuralEvalService == null)
            {
                throw new InvalidOperationException("Neural evaluation service is required for cube evaluation.");
            }

            var contract = options.EvalCubeRequest;
            var board = BoardService.CreateBoard(contract.Board);
            var isWhite = options.IsWhite.Value;

            if (board is not IDoublingCubeModel cubeModel)
            {
                throw new InvalidDataException($"Game modus '{contract.Modus.GetName()}' does not support doubling cube evaluation.");
            }

            // The net scores after-states: the side that just moved is evaluated while the other side is on roll.
            // An offer is decided with the player on roll, which is the opponent's after-state seen inverted.
            // A response is decided with the opponent on roll, which is the player's own after-state.
            // Both after-states were created by the previous turn.
            var afterStateTurn = Math.Max(0, options.TurnNumber.Value - 1);
            var opponentAfterStateTask = PredictAfterStateAsync(board, afterStateTurn, !isWhite, cancellationToken);
            var playerAfterStateTask = PredictAfterStateAsync(board, afterStateTurn, isWhite, cancellationToken);
            await Task.WhenAll(opponentAfterStateTask, playerAfterStateTask);

            cancellationToken.ThrowIfCancellationRequested();

            var playerOnRoll = new GameEquityModel(new GameOutcomeModel(GameOutcomeModel.InvertPerspective(opponentAfterStateTask.Result)));
            var opponentOnRoll = new GameEquityModel(new GameOutcomeModel(GameOutcomeModel.ToCanonical(playerAfterStateTask.Result)));

            var cubeValue = cubeModel.DoublingCubeValue;
            var pointsAway = contract.PointsAwayPlayer;
            var pointsAwayOpp = contract.PointsAwayOpp;
            var ownership = GetOwnership(cubeModel, isWhite);
            var winOnRoll = WinProbability(playerOnRoll);
            var winOpponentOnRoll = WinProbability(opponentOnRoll);

            // every value blends the cubeless (dead cube) match equity with a fully live cube (Janowski), so a
            // double also pays for the cube ownership it hands to the opponent
            // match equity without doubling (game continues at current cube value)
            var noDouble = CubefulEquityCalculator.CalculateEquity(
                MatchEquityCalculator.CalculateEquity(playerOnRoll, pointsAway, pointsAwayOpp, cubeValue),
                winOnRoll,
                pointsAway,
                pointsAwayOpp,
                cubeValue,
                ownership);
            // match equity if player doubles and opponent passes (game ends, player wins cube value)
            var doublePass = MatchEquityCalculator.GetMET(pointsAway - cubeValue, pointsAwayOpp);
            // match equity if player doubles and opponent takes (the opponent owns the doubled cube)
            var doubleTake = CubefulEquityCalculator.CalculateEquity(
                MatchEquityCalculator.CalculateEquityAfterAcceptedDouble(
                    playerOnRoll,
                    pointsAway,
                    pointsAwayOpp,
                    cubeValue,
                    currentPlayerIsTaker: false),
                winOnRoll,
                pointsAway,
                pointsAwayOpp,
                cubeValue * 2,
                CubeOwnership.Opponent);
            // match equity if the opponent doubles and player passes (game ends, opponent wins cube value)
            var pass = MatchEquityCalculator.GetMET(pointsAway, pointsAwayOpp - cubeValue);
            // match equity if the opponent doubles and player takes (the player owns the doubled cube)
            var take = CubefulEquityCalculator.CalculateEquity(
                MatchEquityCalculator.CalculateEquityAfterAcceptedDouble(
                    opponentOnRoll,
                    pointsAway,
                    pointsAwayOpp,
                    cubeValue,
                    currentPlayerIsTaker: true),
                winOpponentOnRoll,
                pointsAway,
                pointsAwayOpp,
                cubeValue * 2,
                CubeOwnership.Player);

            CubeAction shouldOffer;
            var mayDouble = cubeModel.CanOfferDoublingCube(isWhite);
            if (!mayDouble)
            {
                // the opponent owns the cube or the cube is at its maximum
                shouldOffer = CubeAction.NoDouble;
            }
            else if (doubleTake <= doublePass)
            {
                // we expect the opponent takes; compare the accepted double with no double.
                shouldOffer = doubleTake > noDouble ? CubeAction.Double : CubeAction.NoDouble;
            }
            else if (noDouble > doublePass)
            {
                // we expect the opponent passes, but playing on for gammon/backgammon is better than forcing a pass
                shouldOffer = CubeAction.TooGood;
            }
            else
            {
                // we expect the opponent passes and forcing a pass is better than playing on
                shouldOffer = CubeAction.Double;
            }

            // we expect the player takes if their accepted-double equity is at least their pass equity.
            var shouldTake = take >= pass ? CubeAction.Take : CubeAction.Pass;

            return new CubeEvalResultModel
            {
                ShouldOffer = shouldOffer,
                ShouldTake = shouldTake,
                NoDouble = noDouble,
                DoubleTake = doubleTake,
                DoublePass = doublePass,
                Take = take,
                Pass = pass,
            };
        }

        // <inheritdoc />
        public async Task<EvalResult> EvalBoardStateAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.EvalBoardRequest);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);
            ArgumentNullException.ThrowIfNull(options.ContactWeights);

            var contract = options.EvalBoardRequest;
            var boardContract = contract.Board;
            var board = BoardService.CreateBoard(boardContract);
            var isWhite = contract.IsWhite;
            var searchDepth = contract.BotLevel.ToSearchDepth();
            var turnNumber = options.TurnNumber.Value;

            if (searchDepth == SearchDepth.TwoPly && _neuralEvalService != null)
            {
                // we calculate the eval based on a two-ply evaluation of the resulting board state
                var positionIndex = new PositionIndex();
                var twoPlyEval = await CalculateTwoPlyEquityAsync(board, turnNumber, isWhite, positionIndex, cancellationToken);
                return twoPlyEval;
            }

            var eval = CalculateEvalModelWithDiagnostics(board, turnNumber, isWhite);
            return await EvalPositionAsync(board, isWhite, eval, options.ContactWeights, cancellationToken);
        }

        // <inheritdoc />
        public async Task<MoveSequenceModel> EvalMoveSequencesAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.EvalMoveRequest);
            var evalMoves = await EvalMoveSequencesForTrainingAsync(options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return evalMoves.Select(options.EvalMoveRequest.BotLevel);
        }

        // <inheritdoc />
        public async Task<FinalEvalResultModels> EvalMoveSequencesForTrainingAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.EvalMoveRequest);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);
            ArgumentNullException.ThrowIfNull(options.ContactWeights);

            var contract = options.EvalMoveRequest;
            var rolls = contract.Rolls;
            var boardContract = contract.Board;
            var isWhite = contract.IsWhite;

            var board = BoardService.CreateBoard(boardContract);
            // we only evaluate move sequences which result in a unique end board state
            var legalMovesSeq = BoardService.GetUniqueLegalMoveSequences(board, isWhite, rolls, cancellationToken);

            if (legalMovesSeq.Length == 0)
                return [];

            var evalResult = await GetCandidatesByEvalAsync(new FeatureEvalOptions
            {
                Candidates = legalMovesSeq,
                IsWhite = isWhite,
                BotLevel = contract.BotLevel,
                TurnNumber = options.TurnNumber,
                ContactWeights = options.ContactWeights,
                MaxCandidates = options.MaxCandidates,
                PointsAwayPlayer = contract.PointsAwayPlayer,
                PointsAwayOpp = contract.PointsAwayOpp,
            }, board, cancellationToken);

            return [.. evalResult];
        }

        // <inheritdoc />
        public async Task<FinalEvalResultModels> EvalMoveSequenceCandidatesAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.BoardContract);
            ArgumentNullException.ThrowIfNull(options.Candidates);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);
            ArgumentNullException.ThrowIfNull(options.ContactWeights);
            ArgumentNullException.ThrowIfNull(options.BotLevel);
            ArgumentNullException.ThrowIfNull(options.IsWhite);

            if (options.Candidates.Count == 0)
            {
                return [];
            }

            var board = BoardService.CreateBoard(options.BoardContract);
            var evalResult = await GetCandidatesByEvalAsync(options, board, cancellationToken);

            return [.. evalResult];
        }

        // <inheritdoc />
        public NormalizedEvalResultModel EvalPositionForTraining(FeatureEvalOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.BoardContract);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);
            ArgumentNullException.ThrowIfNull(options.IsWhite);

            var board = BoardService.CreateBoard(options.BoardContract);
            var eval = CalculateEvalModelWithDiagnostics(board, options.TurnNumber.Value, options.IsWhite.Value);

            return NormalizedEvalResultModel.From(eval, BoardService.Modus);
        }

        // <inheritdoc />
        public async Task<FinalEvalResultModel> EvalMoveSequenceAsync(FeatureEvalOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.Candidate);
            var evalResult = await EvalMoveSequenceCandidatesAsync(new FeatureEvalOptions
            {
                BoardContract = options.BoardContract,
                IsWhite = options.IsWhite,
                Candidates = [options.Candidate],
                BotLevel = options.BotLevel,
                TurnNumber = options.TurnNumber,
                ContactWeights = options.ContactWeights,
                PointsAwayPlayer = options.PointsAwayPlayer,
                PointsAwayOpp = options.PointsAwayOpp,
            }, cancellationToken);
            return evalResult[0];
        }

        internal async Task<IEnumerable<FinalEvalResultModel>> GetCandidatesByEvalAsync(FeatureEvalOptions options, IBoardModel board, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.BotLevel);
            ArgumentNullException.ThrowIfNull(options.TurnNumber);
            ArgumentNullException.ThrowIfNull(options.Candidates);
            ArgumentNullException.ThrowIfNull(options.ContactWeights);
            ArgumentNullException.ThrowIfNull(options.IsWhite);

            var hasScore = options.PointsAwayPlayer.HasValue;
            if (hasScore != options.PointsAwayOpp.HasValue)
            {
                throw new ArgumentException("The points away of both players must be given together.", nameof(options));
            }

            var evalCount = Math.Min(options.MaxCandidates ?? options.Candidates.Count, options.Candidates.Count);

            if (evalCount <= 0)
            {
                return [];
            }

            var evals = new FinalEvalResultModel[evalCount];
            var searchDepth = options.BotLevel.Value.ToSearchDepth();
            var turnNumber = options.TurnNumber.Value;
            var isWhite = options.IsWhite.Value;

            var batchOnePly = searchDepth != SearchDepth.TwoPly && _neuralEvalService != null;
            if (batchOnePly)
            {
                // we batch the one-ply inference of all candidates instead of predicting them one by one
                await EvalOnePlyCandidatesAsync(options.Candidates, evals, board, turnNumber, isWhite, _neuralEvalService!, cancellationToken);
            }
            else
            {
                // we process the two-ply search or the linear score sequentially on the same board instance;
                // the root candidates of a two-ply search share one reply position index
                var positionIndex = _neuralEvalService == null ? null : new PositionIndex();
                for (var index = 0; index < evalCount; index++)
                {
                    await EvaluateCandidateAsync(index, positionIndex);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (options.PointsAwayPlayer is int pointsAway && options.PointsAwayOpp is int pointsAwayOpp && _neuralEvalService != null)
            {
                // at a match score the candidates are ranked by match winning chance, so gammons count as much as
                // the score makes them worth
                var cubeValue = board is IDoublingCubeModel cube ? cube.DoublingCubeValue : 1;
                foreach (var eval in evals)
                {
                    eval.MatchEquity = CalculateMatchEquity(eval, pointsAway, pointsAwayOpp, cubeValue);
                }

                return evals.OrderByDescending(e => e.MatchEquity);
            }

            // Stable sorting preserves original candidate order for equal evals.
            return evals.OrderByDescending(e => e.Equity);

            async Task EvaluateCandidateAsync(int index, PositionIndex? positionIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var moveSeq = options.Candidates[index];
                var appliedMoves = 0;
                try
                {
                    // we iterate over all possible moves for the active player
                    foreach (var move in moveSeq.Moves)
                    {
                        BoardService.MoveCheckerTo(board, move.From, move.To, isWhite);
                        appliedMoves++;
                    }

                    var eval = CalculateEvalModelWithDiagnostics(board, turnNumber, isWhite);
                    var evalModel = NormalizedEvalResultModel.From(eval, BoardService.Modus);
                    EvalResult evalResult;

                    // a neural service reaches this path only for the two-ply search; one-ply inference is batched above
                    if (_neuralEvalService != null)
                    {
                        // we calculate the equity based on a two-ply evaluation of the resulting board state
                        evalResult = await CalculateTwoPlyEquityAsync(board, turnNumber, isWhite, positionIndex!, cancellationToken);
                    }
                    else
                    {
                        // without a neural network we use the linear score of the active player and his move
                        evalResult = EvalLinearScore(board, isWhite, eval, options.ContactWeights);
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    evals[index] = new FinalEvalResultModel(
                        evalResult.Equity,
                        evalResult.Prediction,
                        moveSeq,
                        evalModel);
                }
                finally
                {
                    for (var moveIndex = appliedMoves - 1; moveIndex >= 0; moveIndex--)
                    {
                        BoardService.UndoMove(board, moveSeq.Moves[moveIndex], isWhite);
                    }
                }
            }
        }

        private async Task EvalOnePlyCandidatesAsync(
            IReadOnlyList<MoveSequenceModel> candidates,
            FinalEvalResultModel[] evals,
            IBoardModel board,
            int turnNumber,
            bool isWhite,
            INeuralEvalService neural,
            CancellationToken cancellationToken)
        {
            var maxBatchSize = GetRequestBatchSize(neural);
            // the feature vector buffers are reused only after a completed inference batch
            var buffers = new float[maxBatchSize][];
            var pendingCandidates = new int[maxBatchSize];
            var pendingModels = new NormalizedEvalResultModel[maxBatchSize];
            var pendingCount = 0;

            for (var index = 0; index < evals.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var moveSeq = candidates[index];
                var appliedMoves = 0;
                try
                {
                    // we iterate over all possible moves for the active player
                    foreach (var move in moveSeq.Moves)
                    {
                        BoardService.MoveCheckerTo(board, move.From, move.To, isWhite);
                        appliedMoves++;
                    }

                    var eval = CalculateEvalModelWithDiagnostics(board, turnNumber, isWhite);
                    var evalModel = NormalizedEvalResultModel.From(eval, BoardService.Modus);

                    // a finished game keeps its exact result and is not sent to inference
                    if (TryGetTerminal(board, isWhite, out var terminal))
                    {
                        evals[index] = new FinalEvalResultModel(terminal.Equity, terminal.Prediction, moveSeq, evalModel);
                    }
                    else
                    {
                        buffers[pendingCount] = neural.ExtractFeatures(evalModel, board, isWhite, buffers[pendingCount]);
                        pendingCandidates[pendingCount] = index;
                        pendingModels[pendingCount] = evalModel;
                        pendingCount++;
                    }
                }
                finally
                {
                    // we restore the board before awaiting; only the extracted feature rows reach inference
                    for (var moveIndex = appliedMoves - 1; moveIndex >= 0; moveIndex--)
                    {
                        BoardService.UndoMove(board, moveSeq.Moves[moveIndex], isWhite);
                    }
                }

                if (pendingCount == maxBatchSize)
                {
                    await FlushAsync();
                }
            }

            await FlushAsync();

            async Task FlushAsync()
            {
                if (pendingCount == 0)
                {
                    return;
                }

                var features = pendingCount == buffers.Length ? buffers : buffers[..pendingCount];
                var predictions = await neural.PredictBatchAsync(features, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                if (predictions.Length != pendingCount)
                {
                    throw new InvalidDataException("Batch inference must return one result per non-terminal candidate.");
                }

                for (var row = 0; row < pendingCount; row++)
                {
                    var candidateIndex = pendingCandidates[row];
                    var evalResult = ToEvalResult(predictions[row]);
                    evals[candidateIndex] = new FinalEvalResultModel(
                        evalResult.Equity,
                        evalResult.Prediction,
                        candidates[candidateIndex],
                        pendingModels[row]);
                }

                Array.Clear(pendingModels, 0, pendingCount);
                pendingCount = 0;
            }
        }

        private Task<EvalResult> CalculateTwoPlyEquityAsync(
            IBoardModel board,
            int turnNumber,
            bool isWhite,
            PositionIndex positionIndex,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_neuralEvalService == null)
            {
                throw new InvalidOperationException("Neural evaluation service is not available for two-ply search.");
            }

            // we check if the game has already ended and return the terminal equity if so
            if (TryGetTerminal(board, isWhite, out var terminalEquity))
            {
                return Task.FromResult(terminalEquity);
            }

            var maxBatchSize = GetRequestBatchSize(_neuralEvalService);
            var evaluator = new TwoPlySearchEvaluator(BoardService, maxBatchSize: maxBatchSize, positionIndex: positionIndex);
            // the feature vector buffers belong to this root search and are reused only after a completed inference batch
            var buffers = new float[maxBatchSize][];
            var nextBuffer = 0;
            // we increase the turn number for the next ply, since the opponent will have played a move
            var twoPlyTurnNumber = turnNumber + 1;

            // we reuse the same board instance for each inference reply, applying and undoing the moves before inference.
            return evaluator.EvaluateAsync(board, isWhite,
                (position, white) =>
                {
                    var prepared = PreparePosition(position, _neuralEvalService, buffers, nextBuffer, twoPlyTurnNumber, white, cancellationToken);
                    nextBuffer++;
                    return prepared;
                }, async positions =>
                {
                    var results = await EvalPreparedPositionsAsync(positions, _neuralEvalService, cancellationToken);
                    nextBuffer = 0;
                    return results;
                }, cancellationToken);
        }

        private PreparedPosition PreparePosition(
            IBoardModel board,
            INeuralEvalService neural,
            float[][] buffers,
            int bufferIndex,
            int turnNumber,
            bool isWhite,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryGetTerminal(board, isWhite, out var terminal))
            {
                return new PreparedPosition(null, terminal);
            }

            var eval = CalculateEvalModelWithDiagnostics(board, turnNumber, isWhite);
            var normalizedEval = NormalizedEvalResultModel.From(eval, BoardService.Modus);

            // we extract the feature vectors into the reusable buffer of the given batch slot
            buffers[bufferIndex] = neural.ExtractFeatures(normalizedEval, board, isWhite, buffers[bufferIndex]);

            return new PreparedPosition(buffers[bufferIndex], null);
        }

        private static async Task<EvalResult[]> EvalPreparedPositionsAsync(IReadOnlyList<PreparedPosition> positions, INeuralEvalService neural, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var evalResults = new EvalResult[positions.Count];
            var features = new List<float[]>(positions.Count);
            var indices = new List<int>(positions.Count);

            for (var index = 0; index < positions.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var position = positions[index];
                if (position.Features == null)
                {
                    evalResults[index] = position.Terminal ?? EvalResult.Inconclusive();
                }
                else
                {
                    features.Add(position.Features);
                    indices.Add(index);
                }
            }

            if (features.Count == 0)
            {
                return evalResults;
            }

            var predictions = await neural.PredictBatchAsync(features.ToArray(), cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (predictions.Length != indices.Count)
            {
                throw new InvalidDataException("Batch inference must return one result per non-terminal reply.");
            }

            for (var row = 0; row < indices.Count; row++)
            {
                evalResults[indices[row]] = ToEvalResult(predictions[row]);
            }

            return evalResults;
        }

        private async Task<EvalResult> EvalPositionAsync(IBoardModel board, bool isWhite, EvalResultModel eval, ContactWeightModel contactWeights, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_neuralEvalService == null)
            {
                return EvalLinearScore(board, isWhite, eval, contactWeights);
            }

            // we check if the game has already ended and return the terminal eval if so
            if (TryGetTerminal(board, isWhite, out var terminal))
            {
                return terminal;
            }

            var evalModel = NormalizedEvalResultModel.From(eval, BoardService.Modus);
            // we calculate the nn model prediction
            var predictions = await _neuralEvalService.PredictAsync(evalModel, board, isWhite, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            return ToEvalResult(predictions);
        }

        private static EvalResult EvalLinearScore(IBoardModel board, bool isWhite, EvalResultModel eval, ContactWeightModel contactWeights)
        {
            // we check if the game has already ended and return the terminal eval if so
            if (TryGetTerminal(board, isWhite, out var terminal))
            {
                return terminal;
            }

            // we use a linear score as equity for non-inference evals
            var score = EvalScoreCalculator.CalculateScore(eval, contactWeights, board.Modus);
            return new EvalResult(score, null);
        }

        /// <summary>
        /// Calculates the match winning chance of the moving player for an evaluated candidate.
        /// </summary>
        /// <param name="eval">The evaluated candidate.</param>
        /// <param name="pointsAway">The points the moving player still needs.</param>
        /// <param name="pointsAwayOpp">The points the opponent still needs.</param>
        /// <param name="cubeValue">The current doubling cube value.</param>
        /// <returns>The match winning chance between 0 and 1.</returns>
        internal static double CalculateMatchEquity(FinalEvalResultModel eval, int pointsAway, int pointsAwayOpp, int cubeValue)
        {
            // TODO: Tavla and Tavli have no doubling cube; replace the Kazaross-XG2 table, which assumes cube play,
            // with a cubeless match equity table per game modus.
            if (eval.Prediction != null)
            {
                var outcome = new GameOutcomeModel(GameOutcomeModel.ToCanonical(eval.Prediction));
                return MatchEquityCalculator.CalculateEquity(new GameEquityModel(outcome), pointsAway, pointsAwayOpp, cubeValue);
            }

            // without outcome probabilities (for example a draw) we map the cubeless equity linearly between
            // losing and winning a single game at the current cube
            var current = MatchEquityCalculator.GetMET(pointsAway, pointsAwayOpp);
            var win = MatchEquityCalculator.GetMET(pointsAway - cubeValue, pointsAwayOpp);
            var lose = MatchEquityCalculator.GetMET(pointsAway, pointsAwayOpp - cubeValue);
            return current + eval.Equity * (win - lose) / 2d;
        }

        private static CubeOwnership GetOwnership(IDoublingCubeModel cubeModel, bool isWhite)
        {
            // the owner flag is true for white and false for black; null is a centred cube
            if (cubeModel.DoublingCubeOwner is not bool ownerIsWhite)
            {
                return CubeOwnership.Centered;
            }

            return ownerIsWhite == isWhite ? CubeOwnership.Player : CubeOwnership.Opponent;
        }

        private static double WinProbability(GameEquityModel model)
        {
            return model.WinSingleP + model.WinGammonP + model.WinBackgammonP;
        }

        private async Task<float[]> PredictAfterStateAsync(IBoardModel board, int turnNumber, bool isWhite, CancellationToken cancellationToken)
        {
            var eval = CalculateEvalModelWithDiagnostics(board, turnNumber, isWhite);
            var normalizedEval = NormalizedEvalResultModel.From(eval, BoardService.Modus);
            return await _neuralEvalService!.PredictAsync(normalizedEval, board, isWhite, cancellationToken);
        }

        private static int GetRequestBatchSize(INeuralEvalService neural)
        {
            return Math.Min(neural.MaxBatchSize, MaxRequestBatchSize);
        }

        private static EvalResult ToEvalResult(float[] predictions)
        {
            var equity = GameEquityModel.CalculateEquity(predictions);
            return new EvalResult(equity, predictions);
        }

        private static bool TryGetTerminal(IBoardModel board, bool isWhite, out EvalResult terminal)
        {
            // some game modes allow a tie
            if (board is IPinModel pinModel && pinModel.BothMothersArePinned)
            {
                terminal = EvalResult.Inconclusive();
                return true;
            }

            var whiteWon = board.BearOffCountWhite == board.WinConditionCount;
            var blackWon = board.BearOffCountBlack == board.WinConditionCount;

            if (!whiteWon && !blackWon)
            {
                terminal = EvalResult.Inconclusive();
                return false;
            }

            var result = board.ToGameResult(Guid.Empty, whiteWon);
            var playerResult = isWhite == whiteWon ? result.WinnerResult : result.LoserResult;
            terminal = playerResult switch
            {
                GameResult.Single => new EvalResult(1d, [1f, 0f, 0f, 0f, 0f]),
                GameResult.Gammon => new EvalResult(2d, [1f, 1f, 0f, 0f, 0f]),
                GameResult.Backgammon => new EvalResult(3d, [1f, 1f, 1f, 0f, 0f]),
                GameResult.LostSingle => new EvalResult(-1d, [0f, 0f, 0f, 0f, 0f]),
                GameResult.LostGammon => new EvalResult(-2d, [0f, 0f, 0f, 1f, 0f]),
                GameResult.LostBackgammon => new EvalResult(-3d, [0f, 0f, 0f, 1f, 1f]),
                // ReSharper disable once RedundantSwitchExpressionArms
                GameResult.Draw => EvalResult.Inconclusive(),
                _ => EvalResult.Inconclusive()
            };
            return true;
        }

        private EvalResultModel CalculateEvalModelWithDiagnostics(IBoardModel board, int turnNumber, bool isWhite)
        {
            using var measurement = EvaluationMetrics.Measure(EvaluationMetrics.Features);
            return CalculateEvalModel(board, turnNumber, isWhite);
        }

        /// <summary>
        /// Calculates the game modus specific evaluation model for the given board state and player perspective.
        /// </summary>
        /// <param name="board">The current board state.</param>
        /// <param name="isWhite">Indicates if the perspective is for the white player.</param>
        /// <param name="turnNumber">The current turn number.</param>
        /// <returns>The evaluation result model.</returns>
        protected abstract EvalResultModel CalculateEvalModel(IBoardModel board, int turnNumber, bool isWhite);
    }

    public readonly struct EvalResult
    {
        public double Equity { get; }

        public float[]? Prediction { get; }

        public EvalResult(double equity, float[]? prediction)
        {
            Equity = equity;
            Prediction = prediction;
        }

        public static EvalResult Inconclusive()
        {
            return new EvalResult(0d, null);
        }
    }
}
