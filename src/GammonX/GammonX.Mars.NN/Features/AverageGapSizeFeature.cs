using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Calculates the average gap size between the players formation.
    /// Large gaps > impossible to form a prime soon
    /// Small gaps > high prime potential
    /// </summary>
    public class AverageGapSizeFeature : IFeature<double>
    {
        // <inheritdoc />
        public double Eval(IBoardModel board, bool isWhite)
        {
            var view = new BoardView(board, isWhite);
            Span<int> positions = stackalloc int[view.Fields.Length];
            var positionCount = 0;

            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.OwnCount(index) > 0)
                {
                    positions[positionCount++] = view.MovementPosition(index);
                }
            }

            // Fevga's black path wraps around the board, so index order is not movement order
            positions[..positionCount].Sort();
            return CalculateAverageGap(positions, positionCount);
        }

        /// <summary>
        /// Returns the average number of empty points between consecutive checker positions
        /// when ordered by movement direction. Returns 0 with fewer than two occupied points.
        /// </summary>
        private static double CalculateAverageGap(ReadOnlySpan<int> sortedMovementPositions, int positionCount)
        {
            if (positionCount <= 1)
                return 0.0;

            double totalGap = 0;
            for (var i = 1; i < positionCount; i++)
            {
                totalGap += sortedMovementPositions[i] - sortedMovementPositions[i - 1] - 1;
            }

            return totalGap / (positionCount - 1);
        }
    }
}
