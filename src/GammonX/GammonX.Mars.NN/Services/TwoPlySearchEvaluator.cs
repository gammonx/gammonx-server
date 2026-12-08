using GammonX.Diagnostics.Engine;
using GammonX.Mars.NN.Models;
using GammonX.Engine.Models;

using GammonX.Engine.Services;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Services
{
    internal readonly record struct PreparedPosition(float[]? Features, EvalResult? Terminal = null);

    internal sealed class TwoPlySearchEvaluator
    {
        private readonly IBoardService _boardService;
        private readonly Func<IBoardModel, IBoardModel> _cloneBoard;
        private readonly int _maxBatchSize;
        private readonly PositionIndex _positionIndex;
        // replies are applied without history and undone from this log
        private readonly MoveUndoLog _undoLog = new();

        public TwoPlySearchEvaluator(
            IBoardService boardService,
            Func<IBoardModel, IBoardModel>? cloneBoard = null,
            int maxBatchSize = 32,
            PositionIndex? positionIndex = null)
        {
            _boardService = boardService ?? throw new ArgumentNullException(nameof(boardService));
            _cloneBoard = cloneBoard ?? (board => board.DeepClone());
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBatchSize);
            _maxBatchSize = maxBatchSize;
            // a search shares one index across its root candidates, so the storage is reused
            _positionIndex = positionIndex ?? new PositionIndex();
        }

        /// <summary>
        /// Evaluates the expected score of the given board over all opponent replies.
        /// </summary>
        /// <remarks>
        /// One working board is reused for every reply: each move sequence is applied, the position is prepared
        /// and the moves are undone before the next reply. Batches are filled across rolls up to the max batch size.
        /// Different rolls often reach the same position; each distinct position is prepared and scored once, and every
        /// reply takes the score of its position. The best reply per roll is chosen in generation order after scoring,
        /// so ties between equal equities resolve exactly as if every reply were scored on its own.
        /// </remarks>
        /// <param name="board">The board to evaluate.</param>
        /// <param name="isWhite">Indicates if the player is white.</param>
        /// <param name="prepare">The function to prepare the position.</param>
        /// <param name="scoreAsync">The function to score the positions asynchronously.</param>
        /// <param name="cancellationToken">Cancels traversal and scoring without returning an incomplete expected score.</param>
        /// <returns>The evaluated score.</returns>
        /// <exception cref="InvalidDataException">Thrown when the input data is invalid.</exception>
        internal async Task<EvalResult> EvaluateAsync(
            IBoardModel board, bool isWhite,
            Func<IBoardModel, bool, PreparedPosition> prepare,
            Func<IReadOnlyList<PreparedPosition>, Task<EvalResult[]>> scoreAsync,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var opponentIsWhite = !isWhite;
            var positions = new List<PreparedPosition>(_maxBatchSize);
            // the score of each distinct position, indexed by its position id
            var positionScores = new List<EvalResult>();
            // every reply and pass in generation order, as its roll and position id
            var replies = new List<(int Roll, int Position)>();
            IBoardModel? working = null;
            var rollIndex = 0;
            _positionIndex.Clear();

            // we iterate over all 21 unique rolls
            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++, rollIndex++)
                {
                    int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                    var sequences = _boardService.GetUniqueLegalMoveSequences(board, opponentIsWhite, rolls, cancellationToken);

                    // we extract the features directly from the board if no legal moves are available, which is the case for a pass
                    if (sequences.Length == 0)
                    {
                        Add(board);
                        if (positions.Count == _maxBatchSize)
                        {
                            await FlushAsync();
                        }
                    }
                    else
                    {
                        if (working == null)
                        {
                            using (EvaluationMetrics.Measure(EvaluationMetrics.ReplyClone))
                            {
                                working = _cloneBoard(board);
                            }
                        }

                        foreach (var sequence in sequences)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            var applied = 0;
                            try
                            {
                                // we first execute the given move sequence
                                foreach (var move in sequence.Moves)
                                {
                                    _boardService.ApplyLegalMove(working, move.From, move.To, opponentIsWhite, _undoLog);
                                    applied++;
                                }
                                // we prepare the feature vectors of a new position
                                Add(working);
                            }
                            finally
                            {
                                // we undo the moves on the working board and restore it to the original state
                                for (var index = applied - 1; index >= 0; index--)
                                {
                                    _boardService.UndoLegalMove(working, _undoLog);
                                }
                            }

                            // we restore before awaiting; only independent feature rows reach inference.
                            if (positions.Count == _maxBatchSize)
                            {
                                await FlushAsync();
                            }
                        }
                    }
                }
            }

            await FlushAsync();

            var bestByRoll = new EvalResult[21];
            Array.Fill(bestByRoll, new EvalResult(double.NegativeInfinity, null));
            foreach (var (roll, position) in replies)
            {
                var score = positionScores[position];
                if (score.Equity > bestByRoll[roll].Equity)
                {
                    bestByRoll[roll] = score;
                }
            }

            return AverageBestReplies(bestByRoll);

            void Add(IBoardModel position)
            {
                var positionId = _positionIndex.GetOrAdd(position, out var added);
                replies.Add((rollIndex, positionId));
                if (added)
                {
                    // position ids are consecutive, so the scores of the prepared rows line up with the ids
                    positions.Add(prepare(position, opponentIsWhite));
                }
            }

            async Task FlushAsync()
            {
                if (positions.Count == 0)
                {
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();

                var scores = await scoreAsync(positions);

                cancellationToken.ThrowIfCancellationRequested();

                if (scores.Length != positions.Count)
                {
                    throw new InvalidDataException("Batch scoring must return one score per reply or pass.");
                }

                positionScores.AddRange(scores);
                positions.Clear();
            }
        }

        private static EvalResult AverageBestReplies(EvalResult[] bestByRoll)
        {
            // we keep equity arithmetic unchanged and average only the selected replies distribution.
            var expectedEquity = 0d;
            const int headCount = GameOutcomeConstraintValidator.FullHeadCount;

            var expectedPrediction = bestByRoll.All(reply => reply.Prediction != null)
                ? new double[headCount]
                : null;

            var rollIndex = 0;
            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++)
                {
                    var reply = bestByRoll[rollIndex++];
                    var weight = die1 == die2 ? 1d : 2d;
                    expectedEquity -= weight * reply.Equity / 36d;

                    if (expectedPrediction == null)
                    {
                        continue;
                    }

                    var prediction = reply.Prediction!.Length == headCount
                        ? reply.Prediction
                        : GameOutcomeModel.ToCanonical(reply.Prediction);

                    expectedPrediction[0] += weight * (1d - prediction[0]) / 36d;

                    // Invert the canonical prediction to the player's perspective.
                    expectedPrediction[1] += weight * prediction[3] / 36d;
                    expectedPrediction[2] += weight * prediction[4] / 36d;
                    expectedPrediction[3] += weight * prediction[1] / 36d;
                    expectedPrediction[4] += weight * prediction[2] / 36d;
                }
            }

            return new EvalResult(
                expectedEquity,
                expectedPrediction == null
                    ? null
                    : Array.ConvertAll(expectedPrediction, value => (float)value));
        }
    }
}
