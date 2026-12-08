using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates mean exact bear-off distance over remaining visible, pinned, and
    /// bar/reserve checkers. Borne-off checkers are excluded from the denominator.
    /// </summary>
    public class AverageDistanceToBearOffFeature : IFeature<double>
    {
        // <inheritdoc />
        public double Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var totalCheckers = view.Bar;
            var totalDistance = totalCheckers * (view.Fields.Length + 1);
            for (var index = 0; index < view.Fields.Length; index++)
            {
                var count = view.RemainingCountAt(index);
                totalCheckers += count;
                if (count > 0)
                {
                    totalDistance += count * view.BearOffDistance(index);
                }
            }
            return totalCheckers > 0 ? (double)totalDistance / totalCheckers : 0.0;
        }
    }
}
