using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    public class AnchorCountFeature : IFeature<int>
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var count = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.IsMadePoint(index))
                {
                    count++;
                }
            }
            return count;
        }
    }
}
