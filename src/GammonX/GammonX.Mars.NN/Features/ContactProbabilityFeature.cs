using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Engine.Board;

namespace GammonX.Mars.NN.Features
{
    public readonly record struct ContactProbabilityResult(
        double HitProbability1,
        double HitProbability2,
        double EscapeProbability1,
        double EscapeProbability2
    );

    /// <summary>
    /// Combined evaluator for hit and escape probabilities.
    /// Generates each dice combinations legal move sequences once and extracts both features.
    /// </summary>
    public sealed class ContactProbabilityFeature : IFeature<(ContactProbabilityResult Player, ContactProbabilityResult Opponent)>
    {
        private readonly IBoardService _boardService;

        public ContactProbabilityFeature(IBoardService boardService)
        {
            _boardService = boardService;
        }

        // <inheritdoc />
        public (ContactProbabilityResult Player, ContactProbabilityResult Opponent) Eval(IBoardModel board, bool isWhite)
        {
            // blots the opponent can hit
            var exposedPlayer = GetExposedCheckers(board, isWhite);
            // blots the player can hit
            var exposedOpp = GetExposedCheckers(board, !isWhite);
            var playerInOppHome = HasCheckersInOpponentHome(board, isWhite);
            var oppInPlayerHome = HasCheckersInOpponentHome(board, !isWhite);

            int hitRolls1P = 0, hitRolls2P = 0, escRolls1P = 0, escRolls2P = 0;
            int hitRolls1O = 0, hitRolls2O = 0, escRolls1O = 0, escRolls2O = 0;

            for (int die1 = 1; die1 <= 6; die1++)
            {
                for (int die2 = die1; die2 <= 6; die2++)
                {
                    var weight = die1 == die2 ? 1 : 2;
                    int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];

                    // we explore opponents moves, used for players hit exposure and opponents escape
                    if (exposedPlayer.Count != 0 || oppInPlayerHome)
                    {
                        var opponentMoves = new ContactVisitor(exposedPlayer, board.Geometry.Of(isWhite));
                        _boardService.ExploreLegalMoveSequences(board, !isWhite, rolls, ref opponentMoves);

                        if (opponentMoves.CanHit1) hitRolls1P += weight;
                        if (opponentMoves.CanHit2) hitRolls2P += weight;
                        if (opponentMoves.CanEscape1) escRolls1O += weight;
                        if (opponentMoves.CanEscape2) escRolls2O += weight;
                    }

                    // we explore players moves, used for opponents hit exposure and players escape
                    if (exposedOpp.Count != 0 || playerInOppHome)
                    {
                        var playerMoves = new ContactVisitor(exposedOpp, board.Geometry.Of(!isWhite));
                        _boardService.ExploreLegalMoveSequences(board, isWhite, rolls, ref playerMoves);

                        if (playerMoves.CanHit1) hitRolls1O += weight;
                        if (playerMoves.CanHit2) hitRolls2O += weight;
                        if (playerMoves.CanEscape1) escRolls1P += weight;
                        if (playerMoves.CanEscape2) escRolls2P += weight;
                    }
                }
            }

            var player = new ContactProbabilityResult(hitRolls1P / 36.0, hitRolls2P / 36.0, escRolls1P / 36.0, escRolls2P / 36.0);
            var opponent = new ContactProbabilityResult(hitRolls1O / 36.0, hitRolls2O / 36.0, escRolls1O / 36.0, escRolls2O / 36.0);
            return (player, opponent);
        }

        private static bool HasCheckersInOpponentHome(IBoardModel board, bool isWhite)
        {
            var opponentGeometry = board.Geometry.Of(!isWhite);
            for (var index = 0; index < board.Fields.Length; index++)
            {
                if (BoardView.CheckerCount(board.Fields[index], isWhite) > 0
                    && opponentGeometry.IsInHome(index))
                {
                    return true;
                }
            }
            return false;
        }

        private static HashSet<int> GetExposedCheckers(IBoardModel board, bool isWhite)
        {
            var exposed = new HashSet<int>();
            for (var index = 0; index < board.Fields.Length; index++)
            {
                // Preserve visible-singleton targets; this calculation does not filter pin state.
                if (BoardView.CheckerCount(board.Fields[index], isWhite) == 1)
                {
                    exposed.Add(index);
                }
            }
            return exposed;
        }

        /// <summary>
        /// Records whether one roll's legal sequences can hit one or two exposed checkers and escape one or two
        /// checkers from a home range.
        /// </summary>
        private struct ContactVisitor : IMoveSequenceVisitor
        {
            private readonly HashSet<int> _exposed;
            private readonly PlayerGeometry _home;

            public ContactVisitor(HashSet<int> exposed, PlayerGeometry home)
            {
                _exposed = exposed;
                _home = home;
            }

            public bool CanHit1 { get; private set; }

            public bool CanHit2 { get; private set; }

            public bool CanEscape1 { get; private set; }

            public bool CanEscape2 { get; private set; }

            public bool Visit(IReadOnlyList<MoveModel> moves)
            {
                int hits = 0, escapes = 0;
                for (var index = 0; index < moves.Count; index++)
                {
                    var move = moves[index];
                    if (_exposed.Contains(move.To)) hits++;
                    if (_home.IsInHome(move.From) && !_home.IsInHome(move.To)) escapes++;
                }

                if (hits >= 1) CanHit1 = true;
                if (hits >= 2) CanHit2 = true;
                if (escapes >= 1) CanEscape1 = true;
                if (escapes >= 2) CanEscape2 = true;
                return CanHit1 && CanHit2 && CanEscape1 && CanEscape2;
            }
        }
    }
}
