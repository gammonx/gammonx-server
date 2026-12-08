using GammonX.Engine.Models;

namespace GammonX.Engine.Board
{
    /// <summary>
    /// One color's view of a board position, reading the board's fields, pins and bar only once.
    /// </summary>
    /// <remarks>
    /// Field values keep the engine convention: negative counts are white checkers, positive counts black checkers.
    /// The movement geometry comes from <see cref="IBoardModel.Geometry"/>.
    /// </remarks>
    public readonly struct BoardView
    {
        private readonly int[]? _pins;
        private readonly int _blockAmount;

        /// <summary>
        /// Gets a value indicating whether this is white's view.
        /// </summary>
        public bool IsWhite { get; }

        /// <summary>
        /// Gets the board fields.
        /// </summary>
        public int[] Fields { get; }

        /// <summary>
        /// Gets the number of this color's checkers on the bar or in reserve.
        /// </summary>
        public int Bar { get; }

        /// <summary>
        /// Gets the movement geometry of this color.
        /// </summary>
        public PlayerGeometry Geometry { get; }

        /// <summary>
        /// Initializes the view of one color on a board.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <param name="isWhite">Indicates whether this is white's view.</param>
        public BoardView(IBoardModel board, bool isWhite)
        {
            IsWhite = isWhite;
            Fields = board.Fields;
            _pins = (board as IPinModel)?.PinnedFields;
            Bar = BarCount(board, isWhite);
            _blockAmount = board.BlockAmount;
            Geometry = board.Geometry.Of(isWhite);
        }

        /// <summary>
        /// Gets the checkers of one color in a signed field value; works for fields and pinned fields.
        /// </summary>
        /// <param name="field">A signed checker count: negative for white, positive for black.</param>
        /// <param name="isWhite">The color to count.</param>
        /// <returns>The checker count of the color, or zero for an empty or opposing field.</returns>
        public static int CheckerCount(int field, bool isWhite)
        {
            return isWhite ? Math.Max(-field, 0) : Math.Max(field, 0);
        }

        /// <summary>
        /// Gets the checkers of one color on the bar or, in Fevga, in reserve.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <param name="isWhite">The color to count.</param>
        /// <returns>The bar count, or zero for a board without a bar.</returns>
        public static int BarCount(IBoardModel board, bool isWhite)
        {
            if (board is IHomeBarModel bar)
            {
                return isWhite ? bar.HomeBarCountWhite : bar.HomeBarCountBlack;
            }

            return 0;
        }

        /// <summary>
        /// Gets this color's free checkers on a point.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The checker count.</returns>
        public int OwnCount(int index)
        {
            return CheckerCount(Fields[index], IsWhite);
        }

        /// <summary>
        /// Gets this color's checkers on a point, including pinned ones.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The checker count.</returns>
        public int RemainingCountAt(int index)
        {
            return OwnCount(index) + (_pins == null ? 0 : CheckerCount(_pins[index], IsWhite));
        }

        /// <summary>
        /// Gets a value indicating whether this color has a single unpinned checker on a point.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns><c>true</c> for a blot.</returns>
        public bool IsBlot(int index)
        {
            return OwnCount(index) == 1 && (_pins == null || _pins[index] == 0);
        }

        /// <summary>
        /// Gets a value indicating whether this color blocks a point, by enough checkers or by pinning an opponent checker.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns><c>true</c> for a made point.</returns>
        public bool IsMadePoint(int index)
        {
            var count = OwnCount(index);
            return count >= _blockAmount
                || (count == _blockAmount - 1 && _pins != null && CheckerCount(_pins[index], !IsWhite) > 0);
        }

        /// <summary>
        /// Gets the movement position of a board index, counted from this color's start point.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The movement position.</returns>
        public int MovementPosition(int index)
        {
            return Geometry.MovementPosition(index);
        }

        /// <summary>
        /// Gets the board index of a movement position along this color's path.
        /// </summary>
        /// <param name="position">The movement position.</param>
        /// <returns>The board index.</returns>
        public int BoardIndex(int position)
        {
            return Geometry.BoardIndex(position);
        }

        /// <summary>
        /// Gets the pips a checker on a point needs to bear off, including the final pip.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The distance.</returns>
        public int BearOffDistance(int index)
        {
            return Fields.Length - MovementPosition(index);
        }
    }
}
