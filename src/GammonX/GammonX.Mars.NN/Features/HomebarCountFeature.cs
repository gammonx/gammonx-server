using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates the number of checkers on the homebar for the given player.
    /// </summary>
    public class HomebarCountFeature : IFeature<int>
    {
        // <inheritdoc />
        public int Eval(IBoardModel board, bool isWhite) => BoardView.BarCount(board, isWhite);
    }
}
