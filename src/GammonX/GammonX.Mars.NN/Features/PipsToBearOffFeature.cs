using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates the geometric pips until all remaining checkers have entered home,
    /// including pinned checkers and checkers on bar/reserve.
    /// </summary>
    public sealed class PipsToBearOffFeature : IFeature<int>
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            var home = isWhite ? board.HomeRangeWhite : board.HomeRangeBlack;
            var homePointCount = Math.Abs(home.End.Value - home.Start.Value) + 1;
            var pips = view.Bar * (view.Fields.Length + 1 - homePointCount);

            for (var index = 0; index < view.Fields.Length; index++)
            {
                var count = view.RemainingCountAt(index);
                if (count > 0)
                {
                    var pipsToBearOff = view.BearOffDistance(index);
                    pips += count * Math.Max(pipsToBearOff - homePointCount, 0);
                }
            }

            return pips;
        }
    }
}
