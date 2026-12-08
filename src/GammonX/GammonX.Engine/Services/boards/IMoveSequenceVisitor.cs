using GammonX.Engine.Models;

namespace GammonX.Engine.Services
{
    /// <summary>
    /// Receives the legal move sequences of <see cref="IBoardService.ExploreLegalMoveSequences{TVisitor}"/>.
    /// </summary>
    public interface IMoveSequenceVisitor
    {
        /// <summary>
        /// Visits one legal move sequence.
        /// </summary>
        /// <param name="moves">The moves of the sequence; only valid during the call, because the exploration reuses the list.</param>
        /// <returns><c>true</c> to stop the exploration once the sequence uses the most dice.</returns>
        bool Visit(IReadOnlyList<MoveModel> moves);
    }
}
