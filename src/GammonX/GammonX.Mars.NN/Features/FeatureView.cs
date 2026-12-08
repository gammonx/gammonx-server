using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Features;

/// <summary>
/// One color's view of a board position, read once per feature evaluation.
/// </summary>
/// <remarks>
/// The board's fields, pins and bar are read through the interfaces only once, and the movement geometry comes from
/// <see cref="FeatureGeometry"/>. The helpers use the same formulas as before, so every feature value stays identical.
/// </remarks>
internal readonly struct FeatureView
{
    private readonly int[]? _pins;
    private readonly int _blockAmount;
    private readonly FeatureGeometry _geometry;

    /// <summary>
    /// Gets a value indicating whether this is white's view.
    /// </summary>
    public bool IsWhite { get; }

    /// <summary>
    /// Gets the board fields; negative counts are white checkers, positive counts black checkers.
    /// </summary>
    public int[] Fields { get; }

    /// <summary>
    /// Gets the number of this color's checkers on the bar or in reserve.
    /// </summary>
    public int Bar { get; }

    /// <summary>
    /// Initializes the view of one color on a board.
    /// </summary>
    /// <param name="board">The board position.</param>
    /// <param name="isWhite">Indicates whether this is white's view.</param>
    public FeatureView(IBoardModel board, bool isWhite)
    {
        IsWhite = isWhite;
        Fields = board.Fields;
        _pins = (board as IPinModel)?.PinnedFields;
        Bar = FeatureBoardGeometry.BarCount(board, isWhite);
        _blockAmount = board.BlockAmount;
        _geometry = FeatureGeometry.Of(board, isWhite);
    }

    /// <summary>
    /// Gets this color's free checkers on a point.
    /// </summary>
    /// <param name="index">The board index.</param>
    /// <returns>The checker count.</returns>
    public int OwnCount(int index)
    {
        return FeatureBoardGeometry.OwnCount(Fields[index], IsWhite);
    }

    /// <summary>
    /// Gets this color's checkers on a point, including pinned ones.
    /// </summary>
    /// <param name="index">The board index.</param>
    /// <returns>The checker count.</returns>
    public int RemainingCountAt(int index)
    {
        return OwnCount(index) + (_pins == null ? 0 : FeatureBoardGeometry.OwnCount(_pins[index], IsWhite));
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
            || (count == _blockAmount - 1 && _pins != null && FeatureBoardGeometry.OwnCount(_pins[index], !IsWhite) > 0);
    }

    /// <summary>
    /// Gets the movement position of a board index, counted from this color's start point.
    /// </summary>
    /// <param name="index">The board index.</param>
    /// <returns>The movement position.</returns>
    public int MovementPosition(int index)
    {
        return _geometry.MovementPositions[index];
    }

    /// <summary>
    /// Gets the board index of a movement position along this color's path.
    /// </summary>
    /// <param name="position">The movement position.</param>
    /// <returns>The board index.</returns>
    public int BoardIndex(int position)
    {
        return _geometry.BoardIndices[position];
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

    /// <summary>
    /// Gets the bear-off distance of this color's rearmost checker; zero means no remaining checkers.
    /// </summary>
    /// <returns>The distance; the bar or reserve is behind every board point.</returns>
    public int RearDistance()
    {
        if (Bar > 0)
        {
            return Fields.Length + 1;
        }

        var distance = 0;
        for (var index = 0; index < Fields.Length; index++)
        {
            if (RemainingCountAt(index) > 0)
            {
                distance = Math.Max(distance, BearOffDistance(index));
            }
        }

        return distance;
    }
}
