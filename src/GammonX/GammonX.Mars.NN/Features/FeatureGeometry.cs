using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Features;

/// <summary>
/// Precomputed movement geometry of one board type for one color.
/// </summary>
/// <remarks>
/// The board operators are pure functions of the fixed geometry of a board type, so their results for the start point
/// are computed once instead of invoking the operator delegates for every point of every evaluated position.
/// </remarks>
internal sealed class FeatureGeometry
{
    private static readonly FeatureGeometry?[] Cache = new FeatureGeometry?[64];

    private readonly Type _boardType;

    /// <summary>
    /// Gets the movement position of each board index, counted from the start point (0) along the color's path.
    /// </summary>
    public int[] MovementPositions { get; }

    /// <summary>
    /// Gets the board index of each movement position along the color's path.
    /// </summary>
    public int[] BoardIndices { get; }

    private FeatureGeometry(IBoardModel board, bool isWhite)
    {
        _boardType = board.GetType();
        var start = isWhite ? board.StartRangeWhite.Start.Value : board.StartRangeBlack.Start.Value;
        var length = board.Fields.Length;
        MovementPositions = new int[length];
        BoardIndices = new int[length];
        for (var index = 0; index < length; index++)
        {
            MovementPositions[index] = board.RecoverRollOperator(isWhite, start, index);
            BoardIndices[index] = board.MoveOperator(isWhite, start, index);
        }
    }

    /// <summary>
    /// Gets the geometry of the board type of <paramref name="board"/> for one color.
    /// </summary>
    /// <param name="board">A board of the requested type.</param>
    /// <param name="isWhite">Indicates whether the geometry is for white.</param>
    /// <returns>The cached geometry, or a new one when the slot belongs to another board type.</returns>
    public static FeatureGeometry Of(IBoardModel board, bool isWhite)
    {
        var slot = (int)board.Modus * 2 + (isWhite ? 1 : 0);
        if ((uint)slot >= (uint)Cache.Length)
        {
            return new FeatureGeometry(board, isWhite);
        }

        var cached = Volatile.Read(ref Cache[slot]);
        var matches = cached != null && cached._boardType == board.GetType() && cached.MovementPositions.Length == board.Fields.Length;
        if (matches)
        {
            return cached!;
        }

        // concurrent first uses compute equal tables, so the last write wins without harm
        var geometry = new FeatureGeometry(board, isWhite);
        Volatile.Write(ref Cache[slot], geometry);
        return geometry;
    }
}
