using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates the length of the longest prime of the given player
    /// </summary>
    public class MaxPrimeLengthFeature : IFeature<int>
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var longest = 0;
            var current = 0;
            for (var position = 0; position < view.Fields.Length; position++)
            {
                var index = view.BoardIndex(position);
                if (view.IsMadePoint(index))
                {
                    current++;
                    longest = Math.Max(longest, current);
                }
                else
                {
                    current = 0;
                }
            }

            return longest;
        }
    }
}
