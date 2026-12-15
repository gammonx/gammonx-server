using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Enums;
using GammonX.Models.History;
using GammonX.Models.History.MAT;

namespace GammonX.Engine.Analysis;

// <inheritdoc />
public sealed class MatchReplayService : IMatchReplayService
{
    /// <inheritdoc />
    public MatchReplay ReplayMatch(
        IParsedMatchHistory history,
        int? matchLength,
        CancellationToken cancellationToken,
        IReadOnlySet<Guid>? gameIds = null)
    {
        ArgumentNullException.ThrowIfNull(history);

        var games = new List<GameReplay>(gameIds?.Count ?? history.Games.Count);
        var whitePoints = 0;
        var blackPoints = 0;

        foreach (var game in history.Games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (gameIds == null || gameIds.Contains(game.Id))
            {
                var context = new GameReplayContext
                {
                    MatchLength = matchLength,
                    WhitePoints = whitePoints,
                    BlackPoints = blackPoints,
                };
                var replay = ReplayGame(game, context, cancellationToken);
                games.Add(replay);
            }

            if (game.Winner != Guid.Empty && game.Winner == game.Player1Id)
            {
                whitePoints += game.Points;
            }
            else if (game.Winner != Guid.Empty && game.Winner == game.Player2Id)
            {
                blackPoints += game.Points;
            }
        }

        return new MatchReplay
        {
            MatchId = history.Id,
            WhitePlayerId = history.Player1Id,
            BlackPlayerId = history.Player2Id,
            MatchLength = matchLength,
            Games = games,
        };
    }

    /// <inheritdoc />
    public GameReplay ReplayGame(IParsedGameHistory history, GameReplayContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(context);

        var replay = new GameReplayRun(history, context);
        var events = history.Events;
        var index = 0;

        while (index < events.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var historyEvent = events[index];
            var isWhite = replay.IsWhite(historyEvent.PlayerId);

            if (historyEvent is MatCubeEvent cubeEvent)
            {
                replay.ApplyCube(cubeEvent.Action, isWhite);
                index++;
            }
            else if (historyEvent is MatRollEvent rollEvent)
            {
                // the moves of a turn are the move events of the rolling player up to the next roll or cube event
                var moves = new List<MoveModel>();
                index++;
                while (index < events.Count && events[index] is MatMoveEvent moveEvent)
                {
                    if (moveEvent.PlayerId != rollEvent.PlayerId || moveEvent.From == null || moveEvent.To == null)
                    {
                        throw replay.Invalid($"move event {index} does not belong to the preceding roll");
                    }

                    var move = new MoveModel(moveEvent.From.Value, moveEvent.To.Value);
                    moves.Add(move);
                    index++;
                }

                var interrupted = history.InterruptedTurn && index == events.Count;
                replay.ApplyTurn(rollEvent.Dice, moves, isWhite, interrupted, cancellationToken);
            }
            else
            {
                throw replay.Invalid($"event {index} of type '{historyEvent.GetType().Name}' is not preceded by a roll");
            }
        }

        return replay.ToGameReplay();
    }

    /// <summary>
    /// Holds the mutable state of one game replay.
    /// </summary>
    private sealed class GameReplayRun
    {
        private readonly IParsedGameHistory _history;
        private readonly GameReplayContext _context;
        private readonly IBoardService _boardService;
        private readonly IBoardModel _board;
        private readonly List<DecisionRecord> _decisions = [];

        private int _turnIndex;
        private bool? _pendingOfferByWhite;
        private bool _cubeDecisionRecorded;
        private bool _gameEndedByPass;

        public GameReplayRun(IParsedGameHistory history, GameReplayContext context)
        {
            _history = history;
            _context = context;
            _boardService = BoardServiceFactory.Create(history.Modus);
            _board = _boardService.CreateBoard();
        }

        public bool IsWhite(Guid playerId)
        {
            if (playerId == _history.Player1Id)
            {
                return true;
            }

            if (playerId == _history.Player2Id)
            {
                return false;
            }

            throw Invalid($"player '{playerId}' is not part of the game");
        }

        public void ApplyCube(CubeAction action, bool isWhite)
        {
            EnsureGameNotEnded();

            if (_board is not IDoublingCubeModel cube)
            {
                throw Invalid($"cube action '{action}' in a game modus without a doubling cube");
            }

            switch (action)
            {
                case CubeAction.Offer:
                {
                    var mayDouble = _pendingOfferByWhite == null && !_cubeDecisionRecorded && cube.CanOfferDoublingCube(isWhite);
                    if (!mayDouble)
                    {
                        throw Invalid("double offered without access to the cube");
                    }

                    AddCubeDecision(CubeAction.Double, isWhite);
                    _pendingOfferByWhite = isWhite;
                    _cubeDecisionRecorded = true;
                    break;
                }
                case CubeAction.Take:
                case CubeAction.Pass:
                {
                    var respondsToOpponent = _pendingOfferByWhite == !isWhite;
                    if (!respondsToOpponent)
                    {
                        throw Invalid($"cube response '{action}' without a double offered by the opponent");
                    }

                    // the response is recorded with the cube state before the double
                    AddCubeDecision(action, isWhite);
                    _pendingOfferByWhite = null;

                    if (action == CubeAction.Take)
                    {
                        cube.AcceptDoublingCubeOffer(isWhite);
                    }
                    else
                    {
                        _gameEndedByPass = true;
                    }

                    break;
                }
                default:
                    throw Invalid($"unknown cube action '{action}'");
            }
        }

        public void ApplyTurn(int[] dice, List<MoveModel> moves, bool isWhite, bool interrupted, CancellationToken cancellationToken)
        {
            EnsureGameNotEnded();

            if (_pendingOfferByWhite != null)
            {
                throw Invalid("roll while a double offer is pending");
            }

            var mayDouble = !_cubeDecisionRecorded && _board is IDoublingCubeModel cube && cube.CanOfferDoublingCube(isWhite);
            if (mayDouble)
            {
                AddCubeDecision(CubeAction.NoDouble, isWhite);
            }

            if (interrupted)
            {
                // A resignation can leave a legal prefix in the history. Preserve the position
                // and any pre-roll cube decision without grading an unfinished checker play.
                var sequences = _boardService.GetLegalMoveSequences(_board, isWhite, dice);
                var validPrefix = sequences.Any(sequence => sequence.Moves.Count > moves.Count
                    && sequence.Moves.Take(moves.Count).SequenceEqual(moves));
                if (!validPrefix)
                {
                    throw Invalid($"invalid interrupted turn {_turnIndex}");
                }

                foreach (var move in moves)
                {
                    ApplyMove(_board, move, isWhite);
                }

                return;
            }

            var before = Snapshot(_board);
            var legalSequences = _boardService.GetUniqueLegalMoveSequences(_board, isWhite, dice, cancellationToken);

            var played = new MoveSequenceModel();
            foreach (var move in moves)
            {
                ApplyMove(_board, move, isWhite);
                played.Moves.Add(move);
            }

            var isLegal = IsLegalResult(before, legalSequences, isWhite);
            if (!isLegal)
            {
                throw Invalid($"the moves of turn {_turnIndex} do not lead to a legal position");
            }

            var decision = new CheckerDecisionRecord
            {
                GameId = _history.Id,
                Modus = _history.Modus,
                TurnIndex = _turnIndex,
                PlayerId = isWhite ? _history.Player1Id : _history.Player2Id,
                IsWhite = isWhite,
                Board = before.ToContract(false),
                CubeValue = CubeValue(before),
                CubeOwner = CubeOwner(before),
                Score = CreateScore(isWhite),
                Dice = dice.ToArray(),
                PlayedSequence = played,
                LegalSequenceCount = legalSequences.Length,
            };
            _decisions.Add(decision);

            _turnIndex++;
            _cubeDecisionRecorded = false;
        }

        public GameReplay ToGameReplay()
        {
            var winnerId = _history.Winner == Guid.Empty ? (Guid?)null : _history.Winner;

            return new GameReplay
            {
                GameId = _history.Id,
                Modus = _history.Modus,
                WhitePlayerId = _history.Player1Id,
                BlackPlayerId = _history.Player2Id,
                WinnerId = winnerId,
                Points = _history.Points,
                Context = _context,
                Decisions = _decisions,
                FinalBoard = Snapshot(_board).ToContract(false),
            };
        }

        public InvalidDataException Invalid(string reason)
        {
            return new InvalidDataException($"Game '{_history.Id}' ({_history.Modus}) cannot be replayed: {reason}.");
        }

        private void ApplyMove(IBoardModel board, MoveModel move, bool isWhite)
        {
            try
            {
                _boardService.MoveCheckerTo(board, move.From, move.To, isWhite);
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidDataException(Invalid($"illegal move {move.From}/{move.To} in turn {_turnIndex}").Message, exception);
            }
        }

        private bool IsLegalResult(IBoardModel before, MoveSequenceModel[] legalSequences, bool isWhite)
        {
            if (legalSequences.Length == 0)
            {
                return _board.Equals(before);
            }

            foreach (var sequence in legalSequences)
            {
                var candidate = Snapshot(before);
                foreach (var move in sequence.Moves)
                {
                    _boardService.MoveCheckerTo(candidate, move.From, move.To, isWhite);
                }

                if (_board.Equals(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        private void AddCubeDecision(CubeAction action, bool isWhite)
        {
            var before = Snapshot(_board);
            var decision = new CubeDecisionRecord
            {
                GameId = _history.Id,
                Modus = _history.Modus,
                TurnIndex = _turnIndex,
                PlayerId = isWhite ? _history.Player1Id : _history.Player2Id,
                IsWhite = isWhite,
                Board = before.ToContract(false),
                CubeValue = CubeValue(before),
                CubeOwner = CubeOwner(before),
                Score = CreateScore(isWhite),
                Action = action,
            };
            _decisions.Add(decision);
        }

        private AwayScore? CreateScore(bool isWhite)
        {
            if (_context.MatchLength is not int matchLength)
            {
                return null;
            }

            var playerPoints = isWhite ? _context.WhitePoints : _context.BlackPoints;
            var opponentPoints = isWhite ? _context.BlackPoints : _context.WhitePoints;
            return new AwayScore
            {
                Player = matchLength - playerPoints,
                Opponent = matchLength - opponentPoints,
            };
        }

        private void EnsureGameNotEnded()
        {
            if (_gameEndedByPass)
            {
                throw Invalid("event after a passed double");
            }
        }

        private static IBoardModel Snapshot(IBoardModel board)
        {
            // a snapshot owns its arrays, so contracts created from it stay valid while the replay board moves on
            return ((BoardBaseImpl)board).CreatePositionSnapshot();
        }

        private static int CubeValue(IBoardModel board)
        {
            return board is IDoublingCubeModel cube ? cube.DoublingCubeValue : 1;
        }

        private static bool? CubeOwner(IBoardModel board)
        {
            return board is IDoublingCubeModel cube ? cube.DoublingCubeOwner : null;
        }
    }
}
