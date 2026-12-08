using GammonX.Models.Contracts;

using GammonX.Diagnostics.Engine;

using GammonX.Engine.Board;
using GammonX.Engine.History;
using GammonX.Engine.Models;

using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    /// <summary>
    /// Provides base implementation for board services used in all variants.
    /// </summary>
    internal abstract class BoardBaseServiceImpl : IBoardService
    {
        /// <summary>
        /// The largest number of fields a color can move from: the bar and every board point.
        /// </summary>
        protected const int MaxMoveableFields = 25;

        // traversal storage is cached per thread, so that services stay stateless and steady-state calls reuse it
        [ThreadStatic]
        private static Traversal? _cachedTraversal;

        // <inheritdoc />
        public abstract GameModus Modus { get; }

        // <inheritdoc />
        public abstract IBoardModel CreateBoard();

        // <inheritdoc />
        public virtual IBoardModel CreateBoard(BoardModelContract contract)
        {
            throw new InvalidOperationException("Cannot create object of abstract class");
        }

        // <inheritdoc />
        public ValueTuple<int, int>[] GetLegalMovesAsFlattenedList(IBoardModel model, bool isWhite, params int[] rolls)
        {
            var sequences = GetLegalMoveSequences(model, isWhite, rolls);
            var moves = ConvertToFlattenedMoves(sequences, model, isWhite);
            return moves.Select(m => (m.From, m.To)).ToArray();
        }

        // <inheritdoc />
        public MoveSequenceModel[] GetLegalMoveSequences(IBoardModel model, bool isWhite, params int[] rolls)
        {
            var traversal = RentTraversal(model, isWhite, rolls, CancellationToken.None);
            try
            {
                // gameplay needs every ordering, so positions are not deduplicated
                ExploreAllOrderings(traversal);

                // We may return moves which lead to the same end board, but do not want to return exact identical move sequences
                return SelectAllowedSequences(traversal, rolls);
            }
            finally
            {
                ReturnTraversal(traversal);
            }
        }

        // <inheritdoc />
        public MoveSequenceModel[] GetUniqueLegalMoveSequences(IBoardModel model, bool isWhite, int[] rolls, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var measurement = EvaluationMetrics.Measure(EvaluationMetrics.MoveGeneration);

            MoveSequenceModel[] unique;
            var traversal = RentTraversal(model, isWhite, rolls, cancellationToken);
            try
            {
                // With identical dice, remaining count and position fully identify a subtree.
                traversal.UseRepeatedStates = model is BoardBaseImpl
                    && traversal.RollCount > 2
                    && traversal.Rolls[0] == traversal.Rolls[traversal.RollCount - 1];

                ExploreUniqueEndPositions(traversal);
                unique = SelectAllowedSequences(traversal, rolls);
                EvaluationMetrics.RecordSequences(traversal.RawSequenceCount, unique.Length);
            }
            finally
            {
                ReturnTraversal(traversal);
            }

            cancellationToken.ThrowIfCancellationRequested();

            return unique;
        }

        // <inheritdoc />
        public bool ExploreLegalMoveSequences<TVisitor>(IBoardModel model, bool isWhite, int[] rolls, ref TVisitor visitor)
            where TVisitor : struct, IMoveSequenceVisitor
        {
            var traversal = RentTraversal(model, isWhite, rolls, CancellationToken.None);
            try
            {
                var maxDepthSeen = 0;
                var satisfied = false;
                ExploreWithVisitor(traversal, ref visitor, ref maxDepthSeen, ref satisfied);
                return satisfied;
            }
            finally
            {
                ReturnTraversal(traversal);
            }
        }

        /// <inheritdoc />
        public bool CanUseAnyRoll(IBoardModel model, bool isWhite, params int[] rolls)
        {
            if (rolls.Length == 0)
            {
                return false;
            }

            Span<int> moveable = stackalloc int[MaxMoveableFields];
            var moveableCount = GetMoveableCheckerFields(model, isWhite, moveable);
            foreach (var from in moveable[..moveableCount])
            {
                foreach (var roll in rolls)
                {
                    if (TryGetDestination(model, isWhite, from, roll, out _))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <inheritdoc />
        public MoveSequenceModel? ResolveMoveSequence(IBoardModel model, bool isWhite, int from, int to, params int[] rolls)
        {
            if (rolls.Length == 0 || !IsMoveableCheckerField(model, isWhite, from))
            {
                return null;
            }

            var remaining = rolls.Order().ToList();
            var highest = remaining[^1];
            var board = model.CloneForMoveGeneration();
            var undoLog = new MoveUndoLog();
            var path = new MoveSequenceModel();
            DiceUse? requiredUse = null;

            // A coordinate shared by a direct bear-off and a chain is interpreted as a single
            // step if it satisfies the turn rules. This also preserves ordered bot batches.
            if (FindPath(from, singleStep: true) || FindPath(from, singleStep: false))
            {
                return path;
            }

            return null;

            bool FindPath(int position, bool singleStep)
            {
                for (var i = 0; i < remaining.Count; i++)
                {
                    var die = remaining[i];
                    if (i > 0 && die == remaining[i - 1])
                    {
                        continue;
                    }

                    // we se next as the step in between before reaching to
                    if (!TryGetDestination(board, isWhite, position, die, out var next) || (singleStep && next != to))
                    {
                        continue;
                    }

                    ApplyStep(board, position, next, isWhite, undoLog);
                    remaining.RemoveAt(i);
                    path.Moves.Add(new MoveModel(position, next));
                    path.UsedDices.Add(die);

                    if (next == to)
                    {
                        if (TurnAllowsPrefix())
                        {
                            return true;
                        }
                    }
                    else if (remaining.Count > 0 && IsMoveableCheckerField(board, isWhite, next) && FindPath(next, singleStep: false))
                    {
                        return true;
                    }

                    path.Moves.RemoveAt(path.Moves.Count - 1);
                    path.UsedDices.RemoveAt(path.UsedDices.Count - 1);
                    remaining.Insert(i, die);
                    UndoStep(board, undoLog);
                }

                return false;
            }

            bool TurnAllowsPrefix()
            {
                var use = BestDiceUse(board, isWhite, remaining, highest, path.UsedDices.Contains(highest), undoLog);
                if (use == DiceUse.All)
                {
                    return true;
                }

                // Only a partial continuation needs comparison with alternatives from the root.
                requiredUse ??= BestDiceUse(model.CloneForMoveGeneration(), isWhite, rolls.Order().ToList(), highest, false, undoLog);
                return use == requiredUse;
            }
        }

        // <inheritdoc />
        public virtual bool CanMoveChecker(IBoardModel model, int from, int roll, bool isWhite)
        {
            // in variants that require it, checkers on the bar have to enter before any other checker moves
            var mustEnterFirst = model is IHomeBarModel { MustEnterFromHomebar: true }
                && model.MustEnterFromHomeBar(isWhite)
                && !model.EntersFromHomeBar(from, isWhite);
            
            if (mustEnterFirst)
            {
                return false;
            }

            if (CanBearOffChecker(model, from, roll, isWhite))
            {
                return true;
            }

            var geometry = model.Geometry.Of(isWhite);
            var newPosition = geometry.Destination(from, roll);
            return model.CanMove(from, newPosition, isWhite);
        }

        // <inheritdoc />
        public virtual bool CanBearOffChecker(IBoardModel model, int from, int roll, bool isWhite)
        {
            return model.CanBearOff(from, roll, isWhite);
        }

        // <inheritdoc />
        public virtual void MoveCheckerTo(IBoardModel model, int from, int to, bool isWhite)
        {
            var roll = model.Geometry.Of(isWhite).RecoverRoll(from, to);
            if (!CanMoveChecker(model, from, roll, isWhite))
            {
                throw new InvalidOperationException($"The given move from '{from}' to '{to}' is illegal for the current board state");
            }

            var moveEvent = HistoryEventFactory.CreateMoveEvent(isWhite, from, to);
            var editableHistory = (IEditableBoardHistory)model.History;
            editableHistory.Add(moveEvent);

            ApplyMove(model, from, to, isWhite, recordHistory: true);
        }

        // <inheritdoc />
        public void UndoMove(IBoardModel model, MoveModel moveToUndo, bool isWhite)
        {
            // we simply invert to move
            PerformMoveCheckerTo(model, moveToUndo.To, moveToUndo.From, isWhite, recordHistory: true);

            var editableHistory = (IEditableBoardHistory)model.History;
            if (model.History.TryPeekLast(out var lastEvent) && lastEvent?.Type == HistoryEventType.Hit)
            {
                // the engine's own hit values expose the field without allocating the value tuple
                var hitFieldIndex = lastEvent.Value is HitEventValueImpl hit
                    ? hit.Field
                    : (lastEvent.Value.GetValue() as Tuple<int, int>)?.Item1;
                
                // we undo the hit by moving the checker back to the field and removing it from the home bar
                if (model is IHomeBarModel homeBarModel && hitFieldIndex != null)
                {
                    homeBarModel.RemoveFromHomeBar(lastEvent.IsWhite, 1);
                    if (lastEvent.IsWhite)
                    {
                        model.Fields[hitFieldIndex.Value] -= 1;
                    }
                    else
                    {
                        model.Fields[hitFieldIndex.Value] += 1;
                    }
                }
                
                editableHistory.TryRemoveLast();
            }

            // we remove the undone move from the history
            editableHistory.TryRemoveLast();
        }

        // <inheritdoc />
        bool IBoardService.MoveChecker(IBoardModel model, int from, int roll, bool isWhite)
        {
            if (!CanMoveChecker(model, from, roll, isWhite))
                throw new InvalidOperationException($"The given move '{from}' with a roll of '{roll}' is illegal for the current board state");

            try
            {
                var newPosition = model.Geometry.Of(isWhite).Destination(from, roll);
                MoveCheckerTo(model, from, newPosition, isWhite);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error moving checker: {ex.Message}");
                return false;
            }
        }

        // <inheritdoc />
        public void AddRollEventToHistory(IBoardModel model, bool isWhite, int[] rolls)
        {
            var rollEvent = HistoryEventFactory.CreateRollEvent(isWhite, rolls);
            var editableHistory = (IEditableBoardHistory)model.History;
            editableHistory.Add(rollEvent);
        }

        // <inheritdoc />
        public void AddCubeEventToHistory(IBoardModel model, bool isWhite, CubeAction cubeAction)
        {
            var cubeEvent = HistoryEventFactory.CreateCubeEvent(isWhite, cubeAction);
            var editableHistory = (IEditableBoardHistory)model.History;
            editableHistory.Add(cubeEvent);
        }

        // <inheritdoc />
        void IBoardService.ApplyLegalMove(IBoardModel model, int from, int to, bool isWhite, MoveUndoLog undoLog)
        {
            ApplyStep(model, from, to, isWhite, undoLog);
        }

        // <inheritdoc />
        void IBoardService.UndoLegalMove(IBoardModel model, MoveUndoLog undoLog)
        {
            UndoStep(model, undoLog);
        }

        /// <summary>
        /// Evaluates all proper <c>from</c> checker fields for the given player and board.
        /// </summary>
        /// <param name="model">Model to operate on.</param>
        /// <param name="isWhite">Indicating if white or black is moving.</param>
        /// <param name="destination">Receives the moveable fields; needs room for <see cref="MaxMoveableFields"/> entries.</param>
        /// <returns>The number of moveable fields written to <paramref name="destination"/>.</returns>
        protected virtual int GetMoveableCheckerFields(IBoardModel model, bool isWhite, Span<int> destination)
        {
            var count = 0;
            var homebarCount = GetHomeBarCount(model, isWhite);
            if (homebarCount > 0 && model is IHomeBarModel homeBarModel)
            {
                // if the player has checkers on the home bar, they can only move those checkers
                destination[count++] = isWhite ? homeBarModel.StartIndexWhite : homeBarModel.StartIndexBlack;

                if (!homeBarModel.MustEnterFromHomebar)
                {
                    count = AddMoveableCheckersFromFields(model, isWhite, destination, count);
                }
            }
            else
            {
                count = AddMoveableCheckersFromFields(model, isWhite, destination, count);
            }

            return count;
        }

        /// <summary>
        /// Applies the board changes of a validated move.
        /// </summary>
        /// <remarks>
        /// Variants that change the board before the move itself, such as pinning in Plakoto, override this method.
        /// </remarks>
        /// <param name="model">Model to operate on.</param>
        /// <param name="from">The start position of the move.</param>
        /// <param name="to">The target position of the move.</param>
        /// <param name="isWhite">Indicates if a white or black checker is moved.</param>
        /// <param name="recordHistory">Indicates whether a hit is recorded in the board history.</param>
        protected virtual void ApplyMove(IBoardModel model, int from, int to, bool isWhite, bool recordHistory)
        {
            PerformMoveCheckerTo(model, from, to, isWhite, recordHistory);
        }

        /// <summary>
        /// Checks if the given move to <c>to</c> would bear it off the board.
        /// </summary>
        /// <param name="model">Model to operate on.</param>
        /// <param name="to">To position value.</param>
        /// <param name="isWhite">Indicates if white or black checker.</param>
        /// <returns>Boolean indicating if the to position bears off.</returns>
        protected virtual bool IsBearOffMove(IBoardModel model, int to, bool isWhite)
        {
            if (isWhite && to == BoardPositions.BearOffWhite)
                return true;
            if (!isWhite && to == BoardPositions.BearOffBlack)
                return true;
            return false;
        }

        /// <summary>
        /// Changes the board for a move: bears off, hits, enters from the bar or moves between points.
        /// </summary>
        /// <param name="model">Model to operate on.</param>
        /// <param name="from">The start position of the move.</param>
        /// <param name="to">The target position of the move.</param>
        /// <param name="isWhite">Indicates if a white or black checker is moved.</param>
        /// <param name="recordHistory">Indicates whether a hit is recorded in the board history.</param>
        protected virtual void PerformMoveCheckerTo(IBoardModel model, int from, int to, bool isWhite, bool recordHistory)
        {
            // we check first if the given from to move bears the checker off
            if (CheckerBorneOff(model, from, to, isWhite))
            {
                return;
            }

            // we check it here because most of the variants actually use hitting
            if (model is IHomeBarModel)
            {
                // we check if we would hit an opponents checker with this move
                EvaluateHitCheckers(model, to, isWhite, recordHistory);
            }

            if (isWhite)
            {
                if (model.EntersFromHomeBar(from, isWhite))
                {
                    ((IHomeBarModel)model).RemoveFromHomeBar(isWhite, 1);
                    // add a negative checker to the new position
                    model.Fields[to] -= 1;
                }
                else
                {
                    // remove a negative checker from the old position
                    model.Fields[from] += 1;
                    // check if its an undo move back to the homebar
                    if (to == BoardPositions.HomeBarWhite && model is IHomeBarModel homeBarModel)
                    {
                        homeBarModel.AddToHomeBar(isWhite, 1);
                    }
                    else
                    {
                        // add a negative checker to the new position
                        model.Fields[to] -= 1;
                    }
                }
            }
            else
            {
                if (model.EntersFromHomeBar(from, isWhite))
                {
                    ((IHomeBarModel)model).RemoveFromHomeBar(isWhite, 1);
                    // add a positive checker to the new position
                    model.Fields[to] += 1;
                }
                else
                {
                    // remove a positive checker from the old position
                    model.Fields[from] -= 1;
                    // check if its an undo move back to the homebar
                    if (to == BoardPositions.HomeBarBlack && model is IHomeBarModel homeBarModel)
                    {
                        homeBarModel.AddToHomeBar(isWhite, 1);
                    }
                    else
                    {
                        // add a positive checker to the new position
                        model.Fields[to] += 1;
                    }
                }
            }
        }

        /// <summary>
        /// Finds the best dice use attainable from a simulated position, stopping at the first complete roll.
        /// </summary>
        /// <param name="board">Working board restored as each continuation unwinds.</param>
        /// <param name="isWhite">Color of the moving checkers.</param>
        /// <param name="remaining">Sorted dice available after the candidate prefix.</param>
        /// <param name="highest">Highest die available at the start of the command.</param>
        /// <param name="usedHighest">Whether the prefix has already spent that die value.</param>
        /// <param name="undoLog">Records the simulated moves.</param>
        /// <returns>The strongest attainable dice-use priority.</returns>
        private DiceUse BestDiceUse(IBoardModel board, bool isWhite, List<int> remaining, int highest, bool usedHighest, MoveUndoLog undoLog)
        {
            if (remaining.Count == 0)
            {
                return DiceUse.All;
            }

            var best = usedHighest ? DiceUse.Highest : DiceUse.Partial;
            if (remaining.Count == 1)
            {
                return CanUseAnyRoll(board, isWhite, remaining[0]) ? DiceUse.All : best;
            }

            Span<CheckerMove> moves = stackalloc CheckerMove[MaxMoveableFields];
            for (var i = 0; i < remaining.Count; i++)
            {
                var die = remaining[i];
                if (i > 0 && die == remaining[i - 1])
                {
                    continue;
                }

                var moveCount = GetMovesForDiceRoll(board, isWhite, die, moves);
                for (var moveIndex = 0; moveIndex < moveCount; moveIndex++)
                {
                    var move = moves[moveIndex];
                    ApplyStep(board, move.From, move.To, isWhite, undoLog);
                    remaining.RemoveAt(i);
                    var use = BestDiceUse(board, isWhite, remaining, highest, usedHighest || die == highest, undoLog);
                    remaining.Insert(i, die);
                    UndoStep(board, undoLog);

                    if (use == DiceUse.All)
                    {
                        return use;
                    }

                    if (use == DiceUse.Highest)
                    {
                        best = use;
                    }
                }
            }

            return best;
        }

        /// <summary>Determines the destination for one die from a candidate checker position.</summary>
        /// <param name="model">Current board position.</param>
        /// <param name="isWhite">Color of the moving checkers.</param>
        /// <param name="from">Candidate starting point.</param>
        /// <param name="roll">Value of the die to try.</param>
        /// <param name="to">Board point or bear-off position when the move succeeds.</param>
        /// <returns>True if the variant permits the step.</returns>
        private bool TryGetDestination(IBoardModel model, bool isWhite, int from, int roll, out int to)
        {
            if (CanBearOffChecker(model, from, roll, isWhite))
            {
                to = isWhite ? BoardPositions.BearOffWhite : BoardPositions.BearOffBlack;
                return true;
            }
            if (CanMoveChecker(model, from, roll, isWhite))
            {
                to = model.Geometry.Of(isWhite).Destination(from, roll);
                return true;
            }
            to = default;
            return false;
        }

        private static void EvaluateHitCheckers(IBoardModel model, int to, bool isWhite, bool recordHistory)
        {
            // ignore undo last moves here
            if (to == BoardPositions.HomeBarWhite || to == BoardPositions.HomeBarBlack)
            {
                return;
            }

            // we know that the opponents checker can be hit, otherwise the move could not have been made
            var opponentOnTarget = isWhite ? model.Fields[to] > 0 : model.Fields[to] < 0;
            if (opponentOnTarget)
            {
                HitChecker(model, to, isWhite, recordHistory);
            }
        }

        private static void HitChecker(IBoardModel model, int fieldIndex, bool isWhite, bool recordHistory)
        {
            if (model is not IHomeBarModel homeBarModel)
            {
                throw new InvalidOperationException("Model does not support hitting checkers.");
            }

            // we remove the opponent checker from the fields and move it to its home bar
            model.Fields[fieldIndex] += isWhite ? -1 : 1;
            homeBarModel.AddToHomeBar(!isWhite, 1);

            // we add a hit event to the game history in order to be able to undo the hit if necessary
            if (recordHistory)
            {
                var hitEvent = HistoryEventFactory.CreateHitEvent(!isWhite, fieldIndex);
                var editableHistory = (IEditableBoardHistory)model.History;
                editableHistory.Add(hitEvent);
            }
        }

        private static bool CheckerBorneOff(IBoardModel model, int from, int to, bool isWhite)
        {
            if (isWhite)
            {
                if (to == BoardPositions.BearOffWhite)
                {
                    // we remove a negative checker from the old position
                    model.Fields[from] += 1;
                    // and bear off the checker
                    model.BearOffChecker(isWhite, 1);
                    return true;
                }
                // we need to handle undone bear offs

                if (from == BoardPositions.BearOffWhite)
                {
                    // we add a negative checker to the old position
                    model.Fields[to] -= 1;
                    // and undo the bear off
                    model.BearOffChecker(isWhite, -1);
                    return true;
                }
            }
            else
            {
                if (to == BoardPositions.BearOffBlack)
                {
                    // we remove a positive checker from the old position
                    model.Fields[from] -= 1;
                    // and bear off the checker
                    model.BearOffChecker(isWhite, 1);
                    return true;
                }
                // we need to handle undone bear offs

                if (from == BoardPositions.BearOffBlack)
                {
                    // we add a positive checker from the old position
                    model.Fields[to] += 1;
                    // and undo the bear off
                    model.BearOffChecker(isWhite, -1);
                    return true;
                }
            }
            return false;
        }

        private static int GetHomeBarCount(IBoardModel model, bool isWhite)
        {
            if (model is IHomeBarModel homebarBoard)
            {
                return isWhite ? homebarBoard.HomeBarCountWhite : homebarBoard.HomeBarCountBlack;
            }
            return 0;
        }

        private static int AddMoveableCheckersFromFields(IBoardModel model, bool isWhite, Span<int> destination, int count)
        {
            var fields = model.Fields;
            for (var index = 0; index < fields.Length; index++)
            {
                if (BoardView.CheckerCount(fields[index], isWhite) > 0)
                {
                    destination[count++] = index;
                }
            }

            return count;
        }

        private bool IsMoveableCheckerField(IBoardModel model, bool isWhite, int field)
        {
            Span<int> moveable = stackalloc int[MaxMoveableFields];
            var count = GetMoveableCheckerFields(model, isWhite, moveable);
            return moveable[..count].Contains(field);
        }

        private static Traversal RentTraversal(IBoardModel model, bool isWhite, int[] rolls, CancellationToken cancellationToken)
        {
            var traversal = _cachedTraversal ?? new Traversal();
            // a nested call on the same thread gets its own storage
            _cachedTraversal = null;
            traversal.Begin(model, isWhite, rolls, cancellationToken);
            return traversal;
        }

        private static void ReturnTraversal(Traversal traversal)
        {
            traversal.End();
            _cachedTraversal = traversal;
        }

        private void ApplyStep(IBoardModel board, int from, int to, bool isWhite, MoveUndoLog undoLog)
        {
            undoLog.Push(MoveUndo.Capture(board, from, to));
            ApplyMove(board, from, to, isWhite, recordHistory: false);
        }

        private static void UndoStep(IBoardModel board, MoveUndoLog undoLog)
        {
            undoLog.Pop().Restore(board);
        }

        private void ExploreAllOrderings(Traversal traversal)
        {
            Span<CheckerMove> moves = stackalloc CheckerMove[MaxMoveableFields];
            var anyMovePossible = false;
            var hasPrevious = false;
            var previousDie = 0;

            for (var i = 0; i < traversal.RollCount; i++)
            {
                if (traversal.IsUsed(i))
                {
                    continue;
                }

                var die = traversal.Rolls[i];
                // Equal dice produce identical subtrees, but different move orderings must be retained.
                var sameAsPrevious = hasPrevious && die == previousDie;
                hasPrevious = true;
                previousDie = die;
                if (sameAsPrevious)
                {
                    continue;
                }

                var moveCount = GetMovesForDiceRoll(traversal.Board, traversal.IsWhite, die, moves);
                if (moveCount == 0)
                {
                    continue;
                }

                anyMovePossible = true;

                for (var moveIndex = 0; moveIndex < moveCount; moveIndex++)
                {
                    var move = moves[moveIndex];
                    ApplyStep(traversal.Board, move.From, move.To, traversal.IsWhite, traversal.Undo);
                    traversal.Push(i, move, die);

                    try
                    {
                        ExploreAllOrderings(traversal);
                    }
                    finally
                    {
                        traversal.Pop(i);
                        UndoStep(traversal.Board, traversal.Undo);
                    }
                }
            }

            if (!anyMovePossible && traversal.Depth > 0)
            {
                traversal.Results.Add(traversal.CreateSequence());
            }
        }

        private void ExploreUniqueEndPositions(Traversal traversal)
        {
            traversal.CancellationToken.ThrowIfCancellationRequested();

            var board = traversal.Board;
            var remaining = traversal.RollCount - traversal.Depth;
            if (traversal.UseRepeatedStates && traversal.Depth > 0 && remaining > 0 && board is BoardBaseImpl)
            {
                // We skip a subtree whose position was already explored with the same number of remaining dice.
                traversal.RepeatedStates.GetOrAdd(board, remaining, out var newState);
                if (!newState)
                {
                    EvaluationMetrics.RecordReusedState();
                    return;
                }
            }

            Span<CheckerMove> moves = stackalloc CheckerMove[MaxMoveableFields];
            var anyMovePossible = false;
            var hasPrevious = false;
            var previousDie = 0;

            for (var i = 0; i < traversal.RollCount; i++)
            {
                if (traversal.IsUsed(i))
                {
                    continue;
                }

                var die = traversal.Rolls[i];
                // skip duplicate dice values — identical values at adjacent indices
                // produce identical sub-trees since the remaining rolls stay sorted
                var sameAsPrevious = hasPrevious && die == previousDie;
                hasPrevious = true;
                previousDie = die;
                if (sameAsPrevious)
                {
                    continue;
                }

                var moveCount = GetMovesForDiceRoll(board, traversal.IsWhite, die, moves);
                if (moveCount == 0)
                {
                    continue;
                }

                anyMovePossible = true;

                for (var moveIndex = 0; moveIndex < moveCount; moveIndex++)
                {
                    traversal.CancellationToken.ThrowIfCancellationRequested();

                    var move = moves[moveIndex];
                    ApplyStep(board, move.From, move.To, traversal.IsWhite, traversal.Undo);
                    traversal.Push(i, move, die);

                    try
                    {
                        ExploreUniqueEndPositions(traversal);
                    }
                    finally
                    {
                        traversal.Pop(i);
                        UndoStep(board, traversal.Undo);
                    }
                }
            }

            if (!anyMovePossible && traversal.Depth > 0)
            {
                traversal.RawSequenceCount++;
                // Keep one representative per end position and dice priority until whole-roll filtering.
                // Different dice can bear the same checker off into the same terminal position.
                var use = remaining == 0 ? DiceUse.All : traversal.UsedDie(traversal.Highest) ? DiceUse.Highest : DiceUse.Partial;
                traversal.Seen.GetOrAdd(board, (int)use, out var newEndPosition);
                if (!newEndPosition)
                {
                    return;
                }

                traversal.Results.Add(traversal.CreateSequence());
            }
        }

        private void ExploreWithVisitor<TVisitor>(
            Traversal traversal,
            ref TVisitor visitor,
            ref int maxDepthSeen,
            ref bool satisfied)
            where TVisitor : struct, IMoveSequenceVisitor
        {
            // we already found a satisfying move sequence at full depth, stop immediately
            if (satisfied && maxDepthSeen == traversal.RollCount)
            {
                return;
            }

            Span<CheckerMove> moves = stackalloc CheckerMove[MaxMoveableFields];
            var anyMovePossible = false;
            var hasPrevious = false;
            var previousDie = 0;

            for (var i = 0; i < traversal.RollCount; i++)
            {
                if (traversal.IsUsed(i))
                {
                    continue;
                }

                var die = traversal.Rolls[i];
                var sameAsPrevious = hasPrevious && die == previousDie;
                hasPrevious = true;
                previousDie = die;
                if (sameAsPrevious)
                {
                    continue;
                }

                var moveCount = GetMovesForDiceRoll(traversal.Board, traversal.IsWhite, die, moves);
                if (moveCount == 0)
                {
                    continue;
                }

                anyMovePossible = true;

                for (var moveIndex = 0; moveIndex < moveCount; moveIndex++)
                {
                    if (satisfied && maxDepthSeen == traversal.RollCount)
                    {
                        return;
                    }

                    var move = moves[moveIndex];
                    ApplyStep(traversal.Board, move.From, move.To, traversal.IsWhite, traversal.Undo);
                    traversal.PushVisited(i, move, die);

                    ExploreWithVisitor(traversal, ref visitor, ref maxDepthSeen, ref satisfied);

                    traversal.PopVisited(i);
                    UndoStep(traversal.Board, traversal.Undo);
                }
            }

            if (!anyMovePossible && traversal.Depth > 0)
            {
                var usedDice = traversal.Depth;
                if (usedDice > maxDepthSeen)
                {
                    // deeper sequences found. previous shallower results are invalid per dice rules
                    maxDepthSeen = usedDice;
                    satisfied = false;
                }

                if (usedDice == maxDepthSeen && visitor.Visit(traversal.VisitedMoves))
                {
                    satisfied = true;
                }
            }
        }

        private int GetMovesForDiceRoll(IBoardModel board, bool isWhite, int diceRoll, Span<CheckerMove> destination)
        {
            Span<int> moveable = stackalloc int[MaxMoveableFields];
            var moveableCount = GetMoveableCheckerFields(board, isWhite, moveable);
            var count = 0;

            foreach (var from in moveable[..moveableCount])
            {
                if (TryGetDestination(board, isWhite, from, diceRoll, out var to))
                {
                    destination[count++] = new CheckerMove(from, to);
                }
            }

            return count;
        }

        /// <summary>
        /// Applies the dice rules to the found sequences and removes identical move sequences, keeping their order.
        /// </summary>
        /// <remarks>
        /// If possible, only sequences that use all dice are allowed; otherwise only sequences that use the highest
        /// die; if the highest die cannot be used at all, every sequence.
        /// </remarks>
        /// <param name="traversal">The traversal holding the found sequences.</param>
        /// <param name="rolls">The dice of the roll.</param>
        /// <returns>The allowed, distinct sequences in the order they were found.</returns>
        private static MoveSequenceModel[] SelectAllowedSequences(Traversal traversal, int[] rolls)
        {
            var sequences = traversal.Results;
            if (sequences.Count == 0)
            {
                return [];
            }

            var totalDice = rolls.Length;
            var maxRoll = rolls.Max();
            var level = AllowedLevel.Any;
            foreach (var sequence in sequences)
            {
                if (sequence.UsedDices.Count == totalDice)
                {
                    level = AllowedLevel.AllDice;
                    break;
                }

                if (sequence.UsedDices.Contains(maxRoll))
                {
                    level = AllowedLevel.HighestDie;
                }
            }

            foreach (var sequence in sequences)
            {
                var allowed = level switch
                {
                    AllowedLevel.AllDice => sequence.UsedDices.Count == totalDice,
                    AllowedLevel.HighestDie => sequence.UsedDices.Contains(maxRoll),
                    _ => true,
                };

                if (allowed && traversal.DistinctSequences.Add(sequence))
                {
                    traversal.Allowed.Add(sequence);
                }
            }

            return traversal.Allowed.ToArray();
        }

        private IEnumerable<MoveModel> ConvertToFlattenedMoves(IEnumerable<MoveSequenceModel> sequences, IBoardModel model, bool isWhite)
        {
            // flatten sequences into a set of (from,to):
            // add all single moves from allowed sequences
            // additionally add collapsed chains (e.g. (0->1,1->3) -> collapsed (0->3))
            // only if all moves in the sequence form a continuous chain.
            var flattenedMoves = new HashSet<(int from, int to)>();
            Span<int> moveable = stackalloc int[MaxMoveableFields];
            var moveableCount = GetMoveableCheckerFields(model, isWhite, moveable);
            var initialMovableFields = new HashSet<int>(moveable[..moveableCount].ToArray());
            foreach (var sequence in sequences)
            {
                var seq = sequence.DeepClone();
                var combinedMoves = GetCombinedMoves(seq, initialMovableFields, true);
                foreach (var move in combinedMoves)
                {
                    flattenedMoves.Add(move);
                }
            }
            return flattenedMoves.Select(s => new MoveModel(s.from, s.to));
        }

        private static HashSet<(int from, int to)> GetCombinedMoves(
            MoveSequenceModel seq,
            HashSet<int> initialMovableFields,
            bool partialCombinedMoves)
        {
            var set = new HashSet<(int from, int to)>();
            if (seq.Moves.Count >= 2)
            {
                // check whether the moves form a genuine chain of the same checkers.
                bool isContinuousChain = true;
                for (int i = 1; i < seq.Moves.Count; i++)
                {
                    if (seq.Moves[i - 1].To != seq.Moves[i].From)
                    {
                        if (partialCombinedMoves)
                        {
                            // the sequence may contain a partial continuous chain move
                            // subtract it from the sequence and handle the remaining moves
                            var partialCollapsed = (seq.Moves[0].From, seq.Moves[i - 1].To);
                            // only add if it is not a no-op such as (5->5)
                            if (partialCollapsed.From != partialCollapsed.To)
                            {
                                set.Add(partialCollapsed);
                                seq.Moves.RemoveRange(0, i);
                            }
                        }
                        isContinuousChain = false;
                        break;
                    }
                }

                if (isContinuousChain)
                {
                    var collapsed = (seq.Moves.First().From, seq.Moves.Last().To);

                    // only add if it is not a no-op such as (5->5)
                    if (collapsed.From != collapsed.To)
                    {
                        set.Add(collapsed);
                    }

                    return set;
                }
            }

            if (partialCombinedMoves)
            {
                // check individual moves and adopt them if necessary
                foreach (var move in seq.Moves)
                {
                    if (initialMovableFields.Contains(move.From))
                    {
                        set.Add((move.From, move.To));
                    }
                }
            }

            return set;
        }

        /// <summary>
        /// The dice rule that selects the allowed sequences of a roll.
        /// </summary>
        private enum AllowedLevel
        {
            Any,
            HighestDie,
            AllDice,
        }

        /// <summary>
        /// A move of one checker found by the move generation.
        /// </summary>
        /// <param name="From">The start position.</param>
        /// <param name="To">The target position.</param>
        private readonly record struct CheckerMove(int From, int To);

        /// <summary>
        /// Holds the state of one move-generation call: the sorted dice and which of them are used, the current path,
        /// the undo log and the reusable position indices and result lists.
        /// </summary>
        /// <remarks>
        /// The sorted dice with a used-dice mask visit the dice in the same order as removing a die from a sorted list
        /// and inserting it back.
        /// </remarks>
        private sealed class Traversal
        {
            private const int InitialDice = 4;
            private const int MaxDice = 31;

            private int _usedMask;
            private int[] _pathFrom = new int[InitialDice];
            private int[] _pathTo = new int[InitialDice];
            private int[] _pathDice = new int[InitialDice];
            private MoveModel[] _visitedPool = CreateVisitedPool(InitialDice);

            public IBoardModel Board { get; private set; } = null!;

            public bool IsWhite { get; private set; }

            public CancellationToken CancellationToken { get; private set; }

            public int[] Rolls { get; private set; } = new int[InitialDice];

            public int RollCount { get; private set; }

            public int Highest { get; private set; }

            public int Depth { get; private set; }

            public bool UseRepeatedStates { get; set; }

            public int RawSequenceCount { get; set; }

            public PositionIndex Seen { get; } = new();

            public PositionIndex RepeatedStates { get; } = new();

            public MoveUndoLog Undo { get; } = new();

            public List<MoveSequenceModel> Results { get; } = [];

            public HashSet<MoveSequenceModel> DistinctSequences { get; } = new(new MoveSequenceModelComparer());

            public List<MoveSequenceModel> Allowed { get; } = [];

            public List<MoveModel> VisitedMoves { get; } = [];

            public void Begin(IBoardModel board, bool isWhite, int[] rolls, CancellationToken cancellationToken)
            {
                if (rolls.Length > MaxDice)
                {
                    throw new ArgumentException("Too many dice.", nameof(rolls));
                }

                EnsureDice(rolls.Length);
                rolls.CopyTo(Rolls, 0);
                Array.Sort(Rolls, 0, rolls.Length);
                Board = board;
                IsWhite = isWhite;
                CancellationToken = cancellationToken;
                RollCount = rolls.Length;
                Highest = RollCount > 0 ? Rolls[RollCount - 1] : 0;
                Depth = 0;
                _usedMask = 0;
                UseRepeatedStates = false;
                RawSequenceCount = 0;
            }

            public void End()
            {
                // the cached traversal must not keep the board or results alive
                Board = null!;
                Seen.Clear();
                RepeatedStates.Clear();
                Undo.Clear();
                Results.Clear();
                DistinctSequences.Clear();
                Allowed.Clear();
                VisitedMoves.Clear();
            }

            public bool IsUsed(int dieIndex)
            {
                return (_usedMask & (1 << dieIndex)) != 0;
            }

            public bool UsedDie(int die)
            {
                for (var index = 0; index < Depth; index++)
                {
                    if (_pathDice[index] == die)
                    {
                        return true;
                    }
                }

                return false;
            }

            public void Push(int dieIndex, CheckerMove move, int die)
            {
                _usedMask |= 1 << dieIndex;
                _pathFrom[Depth] = move.From;
                _pathTo[Depth] = move.To;
                _pathDice[Depth] = die;
                Depth++;
            }

            public void Pop(int dieIndex)
            {
                Depth--;
                _usedMask &= ~(1 << dieIndex);
            }

            public void PushVisited(int dieIndex, CheckerMove move, int die)
            {
                // visitors only read the moves during the call, so the move objects are reused
                var visited = _visitedPool[Depth];
                visited.From = move.From;
                visited.To = move.To;
                VisitedMoves.Add(visited);
                Push(dieIndex, move, die);
            }

            public void PopVisited(int dieIndex)
            {
                Pop(dieIndex);
                VisitedMoves.RemoveAt(VisitedMoves.Count - 1);
            }

            public MoveSequenceModel CreateSequence()
            {
                var sequence = new MoveSequenceModel { Moves = new List<MoveModel>(Depth) };
                for (var index = 0; index < Depth; index++)
                {
                    sequence.Moves.Add(new MoveModel(_pathFrom[index], _pathTo[index]));
                    sequence.UsedDices.Add(_pathDice[index]);
                }

                return sequence;
            }

            private void EnsureDice(int count)
            {
                if (Rolls.Length >= count)
                {
                    return;
                }

                Rolls = new int[count];
                _pathFrom = new int[count];
                _pathTo = new int[count];
                _pathDice = new int[count];
                _visitedPool = CreateVisitedPool(count);
            }

            private static MoveModel[] CreateVisitedPool(int count)
            {
                var pool = new MoveModel[count];
                for (var index = 0; index < count; index++)
                {
                    pool[index] = new MoveModel(0, 0);
                }

                return pool;
            }
        }
    }
}
