using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates how many blots the player has in his start range.
    /// </summary>
    public class BlotInStartRangeCountFeature
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var count = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.IsBlot(index) && view.Geometry.IsInStart(index))
                {
                    count++;
                }
            }
            return count;
        }
    }
}
