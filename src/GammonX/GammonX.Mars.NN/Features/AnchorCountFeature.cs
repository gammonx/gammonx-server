using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Features
{
    public class AnchorCountFeature : IFeature<int>
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new FeatureView(board, isWhite);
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
