using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Features;

/// <summary>
/// Provides checker counts for board features; coordinates are provided by <see cref="FeatureView"/>.
/// </summary>
/// <remarks>
/// Movement positions run from 0 at the owner's first point to 23 at its last point.
/// Physical board indices retain the engine convention: white checkers are negative,
/// black checkers are positive. Fevga's black movement path wraps from index 23 to 0.
/// </remarks>
internal static class FeatureBoardGeometry
{
    /// <summary>
    /// Extracts the nonnegative count belonging to one owner from a signed field value.
    /// Works with either visible fields or pinned fields.
    /// </summary>
    /// <param name="field">A signed checker count: negative for white, positive for black.</param>
    /// <param name="isWhite">The checker owner to count.</param>
    /// <returns>The count's magnitude for the requested owner, or zero for an empty/opposing field.</returns>
    public static int OwnCount(int field, bool isWhite) => isWhite ? Math.Max(-field, 0) : Math.Max(field, 0);

    /// <summary>
    /// Counts the owner's checkers on the hit bar or in Fevga's reserve.
    /// </summary>
    /// <param name="board">Board that may provide bar/reserve state.</param>
    /// <param name="isWhite">The checker owner to count.</param>
    /// <returns>The bar/reserve count, or zero for a board without <see cref="IHomeBarModel"/>.</returns>
    public static int BarCount(IBoardModel board, bool isWhite) => board is IHomeBarModel bar
        ? isWhite ? bar.HomeBarCountWhite : bar.HomeBarCountBlack
        : 0;
}
