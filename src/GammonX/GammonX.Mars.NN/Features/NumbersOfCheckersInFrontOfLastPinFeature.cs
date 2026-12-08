using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Features
{
    /// <summary>
    /// Counts visible player checkers strictly behind the opponent pin nearest
    /// bearing off in the player's home board. Returns zero without a home pin.
    /// </summary>
    public sealed class NumbersOfCheckersInFrontOfLastPinFeature : IFeature<int>
    {
        public int Eval(IBoardModel board, bool isWhite)
        {
            if (board is not IPinModel pins)
                return 0;

            var view = new FeatureView(board, isWhite);
            var pinnedFields = pins.PinnedFields;
            var isInHome = board.IsInHomeOperator;
            var lastPinPosition = -1;
            for (var index = 0; index < pinnedFields.Length; index++)
            {
                if (FeatureBoardGeometry.OwnCount(pinnedFields[index], !isWhite) > 0
                    && isInHome(isWhite, index))
                {
                    lastPinPosition = Math.Max(lastPinPosition, view.MovementPosition(index));
                }
            }

            var count = 0;
            for (var index = 0; index < view.Fields.Length; index++)
            {
                var own = view.OwnCount(index);
                if (own > 0 && view.MovementPosition(index) < lastPinPosition)
                {
                    count += own;
                }
            }
            return count;
        }
    }
}
