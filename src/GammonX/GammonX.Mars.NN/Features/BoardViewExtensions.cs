using GammonX.Engine.Models;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Provides feature-only aggregates over a <see cref="BoardView"/>.
    /// </summary>
    internal static class BoardViewExtensions
    {
        /// <summary>
        /// Gets the bear-off distance of the view's rearmost checker; zero means no remaining checkers.
        /// </summary>
        /// <param name="view">The view of one color.</param>
        /// <returns>The distance; the bar or reserve is behind every board point.</returns>
        public static int RearDistance(this in BoardView view)
        {
            if (view.Bar > 0)
            {
                return view.Fields.Length + 1;
            }

            var distance = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                if (view.RemainingCountAt(index) > 0)
                {
                    distance = Math.Max(distance, view.BearOffDistance(index));
                }
            }

            return distance;
        }
    }
}
