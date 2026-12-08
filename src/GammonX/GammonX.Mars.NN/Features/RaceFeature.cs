using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// A race has no shared board point in the two sides' remaining movement paths.
    /// Includes hidden pinned checkers and entry paths from bar/reserve.
    /// </summary>
    public sealed class RaceFeature : IFeature<bool>
    {
        public bool Eval(IBoardModel board, bool isWhite) =>
            (RemainingPath(board, true) & RemainingPath(board, false)) == 0;

        private static uint RemainingPath(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var rearDistance = view.RearDistance();

            // Every other remaining checker follows a suffix of the rearmost checkers path.
            var firstPosition = Math.Max(view.Fields.Length - rearDistance, 0);
            uint path = 0;

            for (var position = firstPosition; position < view.Fields.Length; position++)
            {
                path |= 1u << view.BoardIndex(position);
            }

            return path;
        }
    }
}
