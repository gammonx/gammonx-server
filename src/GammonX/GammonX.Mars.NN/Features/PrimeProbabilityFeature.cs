using GammonX.Engine.Models;
using GammonX.Engine.Services;
using GammonX.Engine.Board;

using GammonX.Models.Enums;

namespace GammonX.Mars.NN.Features
{
    public readonly record struct PrimeProbabilityResult(
        double PrimeProbabilityPlayer,
        double PrimeProbabilityOpp
    );

    /// <summary>
    /// Calculates the probability of forming a prime (6 consecutive occupied points)
    /// in the next turn for both the player and the opponent.
    /// </summary>
    public class PrimeProbabilityFeature : IFeature<PrimeProbabilityResult>
    {
        private const int PrimeLength = 6;

        private readonly IBoardService _boardService;

        public PrimeProbabilityFeature(IBoardService boardService)
        {
            _boardService = boardService;
        }

        // <inheritdoc />
        public PrimeProbabilityResult Eval(IBoardModel board, bool isWhite)
        {
            var playerCounts = GetCheckerCounts(board, isWhite);
            var oppCounts = GetCheckerCounts(board, !isWhite);

            var playerPrimeRolls = 0;
            var oppPrimeRolls = 0;

            for (var die1 = 1; die1 <= 6; die1++)
            {
                for (var die2 = die1; die2 <= 6; die2++)
                {
                    var isDouble = die1 == die2;
                    var weight = isDouble ? 1 : 2;
                    var diceCount = isDouble ? 4 : 2;
                    int[] rolls = isDouble
                        ? [die1, die1, die1, die1]
                        : [die1, die2];

                    // we check players chance to form a prime, only explore if a prime window
                    // has as many gaps as the available dice count (2 or 4 for doubles)
                    if (CanPotentiallyFormPrime(playerCounts, diceCount))
                    {
                        var playerPrime = new PrimeVisitor(playerCounts);
                        _boardService.ExploreLegalMoveSequences(board, isWhite, rolls, ref playerPrime);
                        if (playerPrime.Found)
                            playerPrimeRolls += weight;
                    }

                    // we check opponents chance to form a prime, same pre check for opponent
                    if (CanPotentiallyFormPrime(oppCounts, diceCount))
                    {
                        var oppPrime = new PrimeVisitor(oppCounts);
                        _boardService.ExploreLegalMoveSequences(board, !isWhite, rolls, ref oppPrime);
                        if (oppPrime.Found)
                            oppPrimeRolls += weight;
                    }
                }
            }

            return new PrimeProbabilityResult(
                playerPrimeRolls / 36.0,
                oppPrimeRolls / 36.0);
        }

        /// <summary>
        /// Returns true if any 6-point window on the board has between 1 and <paramref name="gapsNeeded"/> empty
        /// points, meaning it could become a full prime by filling at most that many gaps with the available dice.
        /// This is a cheap O(24) pre-check to avoid recursive board exploration entirely when
        /// no 6-point window is close enough to completion.
        /// </summary>
        private static bool CanPotentiallyFormPrime(Dictionary<int, int> counts, int gapsNeeded)
        {
            for (var start = 0; start <= 24 - PrimeLength; start++)
            {
                var gaps = 0;
                for (var i = start; i < start + PrimeLength; i++)
                {
                    if (!counts.ContainsKey(i))
                        gaps++;
                }
                if (gaps > 0 && gaps <= gapsNeeded)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Checks whether applying the given move sequence results in 6 or more
        /// consecutive occupied points for the player.
        /// </summary>
        private static bool FormsPrime(Dictionary<int, int> currentCounts, IReadOnlyList<MoveModel> moves)
        {
            // we compute net change per board point
            var deltas = new Dictionary<int, int>();

            foreach (var move in moves)
            {
                var from = move.From;
                var to = move.To;

                if (from != BoardPositions.HomeBarWhite && from != BoardPositions.HomeBarBlack)
                {
                    deltas[from] = deltas.GetValueOrDefault(from) - 1;
                }

                if (to != BoardPositions.BearOffWhite && to != BoardPositions.BearOffBlack)
                {
                    deltas[to] = deltas.GetValueOrDefault(to) + 1;
                }
            }

            // we build resulting count per point and check for a 6-run
            // only touched points need re-evaluation, untouched points keep their original count.
            // we scan the full board range (0-23) for consecutive runs.
            var consecutive = 0;
            for (var i = 0; i < 24; i++)
            {
                var count = currentCounts.GetValueOrDefault(i) + deltas.GetValueOrDefault(i);
                if (count > 0)
                {
                    consecutive++;
                    if (consecutive >= PrimeLength)
                        return true;
                }
                else
                {
                    consecutive = 0;
                }
            }

            return false;
        }

        /// <summary>
        /// Gets the checker count per board index for the given player.
        /// Counts are always positive (absolute value).
        /// </summary>
        private static Dictionary<int, int> GetCheckerCounts(IBoardModel board, bool isWhite)
        {
            var counts = new Dictionary<int, int>();
            var fields = board.Fields;
            for (var index = 0; index < fields.Length; index++)
            {
                var count = BoardView.CheckerCount(fields[index], isWhite);
                if (count > 0)
                {
                    counts[index] = count;
                }
            }
            return counts;
        }

        /// <summary>
        /// Records whether a legal sequence of one roll forms a prime.
        /// </summary>
        private struct PrimeVisitor : IMoveSequenceVisitor
        {
            private readonly Dictionary<int, int> _counts;

            public PrimeVisitor(Dictionary<int, int> counts)
            {
                _counts = counts;
            }

            public bool Found { get; private set; }

            public bool Visit(IReadOnlyList<MoveModel> moves)
            {
                if (FormsPrime(_counts, moves))
                {
                    Found = true;
                    return true;
                }

                return false;
            }
        }
    }
}
