namespace GammonX.Engine.Board
{
    /// <summary>
    /// Precomputed movement geometry of one board type for both colors.
    /// </summary>
    /// <remarks>
    /// The movement rules of a board type depend only on its fixed geometry, so they are computed once per board type
    /// and looked up instead of being evaluated for every point of every position.
    /// </remarks>
    public sealed class BoardGeometry
    {
        private const int FieldCount = 24;
        private const int DefaultHomeEndWhite = 23;
        private const int DefaultHomeEndBlack = 0;
        private const int FevgaHomeEndBlack = 11;
        private const int FevgaStartBlack = 12;

        /// <summary>
        /// Gets the geometry of white.
        /// </summary>
        public PlayerGeometry White { get; }

        /// <summary>
        /// Gets the geometry of black.
        /// </summary>
        public PlayerGeometry Black { get; }

        /// <summary>
        /// Gets the Backgammon geometry, the default geometry.
        /// </summary>
        internal static BoardGeometry Backgammon { get; } = CreateDefault();

        /// <summary>
        /// Gets the Tavla geometry, the default geometry.
        /// </summary>
        internal static BoardGeometry Tavla { get; } = CreateDefault();

        /// <summary>
        /// Gets the Portes geometry, the default geometry.
        /// </summary>
        internal static BoardGeometry Portes { get; } = CreateDefault();

        /// <summary>
        /// Gets the Plakoto geometry; checkers move like in the default geometry, pinning does not change the paths.
        /// </summary>
        internal static BoardGeometry Plakoto { get; } = CreateDefault();

        /// <summary>
        /// Gets the Fevga geometry: white moves like in the default geometry, black enters at index 12, wraps from 23
        /// to 0 and bears off from 6–11.
        /// </summary>
        internal static BoardGeometry Fevga { get; } = CreateFevga();

        private BoardGeometry(PlayerGeometry white, PlayerGeometry black)
        {
            White = white;
            Black = black;
        }

        /// <summary>
        /// Gets the geometry of one color.
        /// </summary>
        /// <param name="isWhite"><c>true</c> for white, <c>false</c> for black.</param>
        /// <returns>The geometry of the color.</returns>
        public PlayerGeometry Of(bool isWhite)
        {
            return isWhite ? White : Black;
        }

        /// <summary>
        /// Creates the default geometry: white moves from index 0 to 23 and bears off from 18–23, black moves from 23
        /// to 0 and bears off from 5–0.
        /// </summary>
        /// <returns>The default geometry.</returns>
        private static BoardGeometry CreateDefault()
        {
            var white = CreateWhite();
            var black = new PlayerGeometry(
                isWhite: false,
                FieldCount,
                startIndex: 23,
                homeStart: 5,
                homeEnd: DefaultHomeEndBlack,
                PlayerGeometry.PathKind.Descending,
                home: (0, 5),
                start: (18, 23));
            return new BoardGeometry(white, black);
        }

        private static BoardGeometry CreateFevga()
        {
            var white = CreateWhite();
            var black = new PlayerGeometry(
                isWhite: false,
                FieldCount,
                startIndex: FevgaStartBlack,
                homeStart: 6,
                homeEnd: FevgaHomeEndBlack,
                PlayerGeometry.PathKind.FevgaBlack,
                home: (6, 11),
                start: (12, 17));
            return new BoardGeometry(white, black);
        }

        private static PlayerGeometry CreateWhite()
        {
            // white moves alike in every variant
            return new PlayerGeometry(
                isWhite: true,
                FieldCount,
                startIndex: 0,
                homeStart: 18,
                homeEnd: DefaultHomeEndWhite,
                PlayerGeometry.PathKind.Ascending,
                home: (18, 23),
                start: (0, 5));
        }
    }
}
