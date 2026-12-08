using GammonX.Engine.Models;

namespace GammonX.Engine.Services
{
    /// <summary>
    /// Holds the board state one move can change, so that the move can be undone without a history.
    /// </summary>
    /// <remarks>
    /// A move changes at most the fields and pinned fields of its two points, the bar counts and the bear-off counts:
    /// hits and pins happen on the target point, unpins on the start point. Restoring these values undoes any move
    /// of any variant exactly.
    /// </remarks>
    internal readonly struct MoveUndo
    {
        private readonly int _from;
        private readonly int _to;
        private readonly int _fieldFrom;
        private readonly int _fieldTo;
        private readonly int _pinFrom;
        private readonly int _pinTo;
        private readonly int _barWhite;
        private readonly int _barBlack;
        private readonly int _bearOffWhite;
        private readonly int _bearOffBlack;

        private MoveUndo(IBoardModel model, int from, int to)
        {
            _from = from;
            _to = to;

            var fields = model.Fields;
            var pins = (model as IPinModel)?.PinnedFields;
            if ((uint)from < (uint)fields.Length)
            {
                _fieldFrom = fields[from];
                _pinFrom = pins?[from] ?? 0;
            }

            if ((uint)to < (uint)fields.Length)
            {
                _fieldTo = fields[to];
                _pinTo = pins?[to] ?? 0;
            }

            if (model is IHomeBarModel bar)
            {
                _barWhite = bar.HomeBarCountWhite;
                _barBlack = bar.HomeBarCountBlack;
            }

            _bearOffWhite = model.BearOffCountWhite;
            _bearOffBlack = model.BearOffCountBlack;
        }

        /// <summary>
        /// Captures the state a move from <paramref name="from"/> to <paramref name="to"/> can change.
        /// </summary>
        /// <param name="model">The board before the move.</param>
        /// <param name="from">The start position of the move.</param>
        /// <param name="to">The target position of the move.</param>
        /// <returns>The captured state.</returns>
        public static MoveUndo Capture(IBoardModel model, int from, int to)
        {
            return new MoveUndo(model, from, to);
        }

        /// <summary>
        /// Restores the captured state.
        /// </summary>
        /// <param name="model">The board after the move.</param>
        public void Restore(IBoardModel model)
        {
            var fields = model.Fields;
            var pins = (model as IPinModel)?.PinnedFields;
            if ((uint)_from < (uint)fields.Length)
            {
                fields[_from] = _fieldFrom;
                if (pins != null)
                {
                    pins[_from] = _pinFrom;
                }
            }

            if ((uint)_to < (uint)fields.Length)
            {
                fields[_to] = _fieldTo;
                if (pins != null)
                {
                    pins[_to] = _pinTo;
                }
            }

            if (model is IHomeBarModel bar)
            {
                RestoreBar(bar, true, _barWhite - bar.HomeBarCountWhite);
                RestoreBar(bar, false, _barBlack - bar.HomeBarCountBlack);
            }

            RestoreBearOff(model, true, _bearOffWhite - model.BearOffCountWhite);
            RestoreBearOff(model, false, _bearOffBlack - model.BearOffCountBlack);
        }

        private static void RestoreBar(IHomeBarModel bar, bool isWhite, int difference)
        {
            if (difference != 0)
            {
                bar.AddToHomeBar(isWhite, difference);
            }
        }

        private static void RestoreBearOff(IBoardModel model, bool isWhite, int difference)
        {
            if (difference != 0)
            {
                model.BearOffChecker(isWhite, difference);
            }
        }
    }

    /// <summary>
    /// Stacks the undo records of moves applied without history, so that they can be undone in reverse order.
    /// </summary>
    internal sealed class MoveUndoLog
    {
        private MoveUndo[] _entries = new MoveUndo[8];

        /// <summary>
        /// Gets the number of moves that can be undone.
        /// </summary>
        public int Count { get; private set; }

        /// <summary>
        /// Records the undo state of a move about to be applied.
        /// </summary>
        /// <param name="undo">The captured state.</param>
        public void Push(MoveUndo undo)
        {
            if (Count == _entries.Length)
            {
                Array.Resize(ref _entries, _entries.Length * 2);
            }

            _entries[Count++] = undo;
        }

        /// <summary>
        /// Removes the undo state of the last applied move.
        /// </summary>
        /// <returns>The captured state.</returns>
        /// <exception cref="InvalidOperationException">No move is recorded.</exception>
        public MoveUndo Pop()
        {
            if (Count == 0)
            {
                throw new InvalidOperationException("No move to undo.");
            }

            return _entries[--Count];
        }

        /// <summary>
        /// Forgets all recorded moves.
        /// </summary>
        public void Clear()
        {
            Count = 0;
        }
    }
}
