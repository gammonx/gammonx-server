using GammonX.Models.Enums;

namespace GammonX.Engine.Board
{
    /// <summary>
    /// Precomputed movement geometry of one board type for one color.
    /// </summary>
    /// <remarks>
    /// Movement positions run from 0 at the color's start point to 23 at its last point; board indices keep the engine
    /// convention. Per-point values are precomputed tables. Moves and recovered rolls are plain arithmetic on the raw
    /// positions, including the bar and bear-off positions and targets beyond the board, so that callers can detect
    /// bear-offs and out-of-range moves.
    /// </remarks>
    public sealed class PlayerGeometry
    {
        private const int FevgaBlackStart = 12;
        private const int FevgaBlackHomeEnd = 11;

        private readonly PathKind _pathKind;
        private readonly int[] _movementPositions;
        private readonly int[] _boardIndices;
        private readonly int[] _bearOffPips;
        private readonly bool[] _home;
        private readonly bool[] _start;

        internal PlayerGeometry(
            bool isWhite,
            int fieldCount,
            int startIndex,
            int homeStart,
            int homeEnd,
            PathKind pathKind,
            (int First, int Last) home,
            (int First, int Last) start)
        {
            IsWhite = isWhite;
            HomeStart = homeStart;
            HomeEnd = homeEnd;
            _pathKind = pathKind;
            MovesUp = pathKind != PathKind.Descending;
            BarPosition = isWhite ? BoardPositions.HomeBarWhite : BoardPositions.HomeBarBlack;
            _movementPositions = new int[fieldCount];
            _boardIndices = new int[fieldCount];
            _bearOffPips = new int[fieldCount];
            _home = new bool[fieldCount];
            _start = new bool[fieldCount];
            for (var index = 0; index < fieldCount; index++)
            {
                _movementPositions[index] = RecoverRoll(startIndex, index);
                _boardIndices[index] = Destination(startIndex, index);
                _bearOffPips[index] = 1 + Math.Abs(RecoverRoll(index, homeEnd));
                _home[index] = index >= home.First && index <= home.Last;
                _start[index] = index >= start.First && index <= start.Last;
            }
        }

        /// <summary>
        /// Gets a value indicating whether this is the geometry of white.
        /// </summary>
        public bool IsWhite { get; }

        /// <summary>
        /// Gets the number of board points.
        /// </summary>
        public int FieldCount => _movementPositions.Length;

        /// <summary>
        /// Gets the board index where the home range begins, seen in movement direction.
        /// </summary>
        internal int HomeStart { get; }

        /// <summary>
        /// Gets the last board index of the home range; a checker moving one point beyond it bears off exactly.
        /// </summary>
        internal int HomeEnd { get; }

        /// <summary>
        /// Gets a value indicating whether raw move targets grow at the end of the path, so that targets above
        /// <see cref="HomeEnd"/> are bear-offs; otherwise targets below it are.
        /// </summary>
        internal bool MovesUp { get; }

        /// <summary>
        /// Gets the bar position of the color.
        /// </summary>
        internal int BarPosition { get; }

        /// <summary>
        /// Gets the movement position of a board index, counted from the color's start point.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The movement position, from 0 to <see cref="FieldCount"/> - 1.</returns>
        public int MovementPosition(int index)
        {
            return _movementPositions[index];
        }

        /// <summary>
        /// Gets the board index of a movement position along the color's path.
        /// </summary>
        /// <param name="position">The movement position.</param>
        /// <returns>The board index.</returns>
        public int BoardIndex(int position)
        {
            return _boardIndices[position];
        }

        /// <summary>
        /// Gets the pips a checker on a board index needs to bear off, including the final pip.
        /// </summary>
        /// <param name="index">The board index.</param>
        /// <returns>The pip count of one checker.</returns>
        public int BearOffPips(int index)
        {
            return _bearOffPips[index];
        }

        /// <summary>
        /// Gets a value indicating whether a position lies in the color's home range.
        /// </summary>
        /// <param name="position">Any position; the bar and bear-off positions are outside the home range.</param>
        /// <returns><c>true</c> for a board index of the home range.</returns>
        public bool IsInHome(int position)
        {
            return (uint)position < (uint)_home.Length && _home[position];
        }

        /// <summary>
        /// Gets a value indicating whether a position lies in the color's start range.
        /// </summary>
        /// <param name="position">Any position; the bar and bear-off positions are outside the start range.</param>
        /// <returns><c>true</c> for a board index of the start range.</returns>
        public bool IsInStart(int position)
        {
            return (uint)position < (uint)_start.Length && _start[position];
        }

        /// <summary>
        /// Gets the raw target of moving a checker by a distance.
        /// </summary>
        /// <param name="from">A board index or the color's bar position.</param>
        /// <param name="distance">The distance.</param>
        /// <returns>The target; lies beyond the board when the checker bears off.</returns>
        public int Destination(int from, int distance)
        {
            switch (_pathKind)
            {
                case PathKind.Ascending:
                    return from + distance;
                case PathKind.Descending:
                    return from - distance;
                default:
                    // checkers on the bar enter as if they stood on the last home point
                    var start = from == BoardPositions.HomeBarBlack ? FevgaBlackHomeEnd : from;
                    return (start + distance) % FieldCount;
            }
        }

        /// <summary>
        /// Gets the roll that moves a checker from one position to another.
        /// </summary>
        /// <param name="from">A board index or the color's bar position.</param>
        /// <param name="to">A board index or the color's bear-off position.</param>
        /// <returns>The roll.</returns>
        public int RecoverRoll(int from, int to)
        {
            switch (_pathKind)
            {
                case PathKind.Ascending:
                    return to == BoardPositions.BearOffWhite ? HomeEnd + 1 - from : to - from;
                case PathKind.Descending:
                    return to == BoardPositions.BearOffBlack ? from - HomeEnd + 1 : from - to;
                default:
                    return FevgaBlackRecoverRoll(from, to);
            }
        }

        private int FevgaBlackRecoverRoll(int from, int to)
        {
            if (from == BoardPositions.HomeBarBlack && to == BoardPositions.BearOffBlack)
            {
                return 25;
            }

            if (to == BoardPositions.BearOffBlack && from == FevgaBlackStart)
            {
                return 24;
            }

            var start = from == BoardPositions.HomeBarBlack ? FevgaBlackHomeEnd : from;
            var end = to == BoardPositions.BearOffBlack ? FevgaBlackHomeEnd + 1 : to;
            return (end - start + FieldCount) % FieldCount;
        }

        /// <summary>
        /// The movement rule of a color's path.
        /// </summary>
        internal enum PathKind
        {
            /// <summary>
            /// Board indices grow along the path; targets beyond the last index are bear-offs.
            /// </summary>
            Ascending,

            /// <summary>
            /// Board indices shrink along the path; targets below index 0 are bear-offs.
            /// </summary>
            Descending,

            /// <summary>
            /// Black in Fevga: enters at index 12 from the bar, wraps from index 23 to 0 and bears off beyond index 11.
            /// </summary>
            FevgaBlack,
        }
    }
}
