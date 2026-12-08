using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Counts player made points ahead of the opponent's rearmost remaining
    /// checker, including pinned opponents and opponents on bar/reserve.
    /// </summary>
    public class AnchorCountInFrontFeature : IFeature<int>
    {
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var opponent = new BoardView(board, !isWhite);
            var opponentRearDistance = opponent.RearDistance();
            var count = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.IsMadePoint(index)
                    && opponent.BearOffDistance(index) < opponentRearDistance)
                {
                    count++;
                }
            }
            return count;
        }
    }
}
