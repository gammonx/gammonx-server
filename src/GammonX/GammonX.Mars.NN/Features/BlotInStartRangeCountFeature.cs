using GammonX.Engine.Models;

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
            var view = new FeatureView(board, isWhite);
            var isInStart = board.IsInStartOperator;
            var count = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.IsBlot(index) && isInStart(isWhite, index))
                {
                    count++;
                }
            }
            return count;
        }
    }
}
