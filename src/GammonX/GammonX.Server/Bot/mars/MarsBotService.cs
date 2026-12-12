using GammonX.Engine.Extensions;
using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

using GammonX.Server.Models;
using GammonX.Server.Services;
using GammonX.Diagnostics.Server;

namespace GammonX.Server.Bot
{
    // <inheritdoc />
    public class MarsBotService : IBotService
    {
        private readonly MarsClient _httpClient;

        public MarsBotService(MarsClient httpClient)
        {
            _httpClient = httpClient;
        }

        // <inheritdoc />
        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
        {
            return _httpClient.IsHealthyAsync(cancellationToken);
        }

        // <inheritdoc />
        public async Task<MoveSequenceModel> GetNextMovesAsync(
            IMatchSessionModel matchSession, 
            Guid playerId,
            CancellationToken cancellationToken)
        {
            try
            {
                var gameSession = matchSession.GetGameSession(matchSession.GameRound);
                if (gameSession == null)
                    throw new InvalidOperationException($"No game session exists for round {matchSession.GameRound}.");

                var modus = gameSession.Modus;

                // bot plays with black checkers
                var isWhite = IsWhite(matchSession, playerId);
                var boardContract = gameSession.BoardModel.ToContract(false);
                var rolls = gameSession.DiceRolls.GetRemainingRolls();

                // cash games are money play: the moves are ranked by cubeless equity instead of match winning chance
                var isMatchPlay = matchSession.Type != MatchType.CashGame;
                EvalMoveRequestContract parameters = new EvalMoveRequestContract
                {
                    Modus = modus,
                    Board = boardContract,
                    Rolls = rolls,
                    IsWhite = isWhite,
                    BotLevel = matchSession.BotLevel,
                    TurnNumber = gameSession.TurnNumber,
                    PointsAwayPlayer = isMatchPlay ? matchSession.PointsAway(playerId) : null,
                    PointsAwayOpp = isMatchPlay ? matchSession.PointsAway(GetOtherPlayerId(matchSession, playerId)) : null,
                };

                try
                {
                    var result = await _httpClient.GetMoveEvalAsync(parameters, cancellationToken);
                    var moveSeq = result.Payload.MoveSequence;
                    return moveSeq;
                }
                catch (Exception ex) when (parameters.BotLevel == BotLevel.Expert && IsTimeout(ex, cancellationToken))
                {
                    Serilog.Log.Error(ex, "Expert bot move evaluation timed out for match {matchId}, falling back to hard level.", matchSession.Id);
                    ServerMetrics.BotFallbacks.Add(1, new KeyValuePair<string, object?>("operation", "move.expert_to_hard"));
                    // we currently have a performance bottleneck when 2ply calculation exceeds configured timeout
                    // we fall back to a 1ply evaluation instead
                    parameters.BotLevel = BotLevel.Hard;
                    var result = await _httpClient.GetMoveEvalAsync(parameters, cancellationToken);
                    var moveSeq = result.Payload.MoveSequence;
                    return moveSeq;
                }
                catch (Exception)
                {
                    // debugging purposes only
                    throw;
                }
            }
            catch (Exception)
            {
                // debugging purposes only
                throw;
            }
        }

        // <inheritdoc />
        public async Task<bool> ShouldTakeDouble(
            IMatchSessionModel matchSession,
            Guid playerId,
            CancellationToken cancellationToken)
        {
            try
            {
                var gameSession = matchSession.GetGameSession(matchSession.GameRound);
                if (gameSession == null)
                {
                    throw new InvalidOperationException($"No game session exists for round {matchSession.GameRound}.");
                }

                var modus = gameSession.Modus;

                // bot plays with black checkers
                var isWhite = IsWhite(matchSession, playerId);
                var boardContract = gameSession.BoardModel.ToContract(false);

                var matchLength = matchSession.Type.GetMaxPoints();
                EvalCubeRequestContract parameters = new EvalCubeRequestContract
                {
                    Board = boardContract,
                    IsWhite = isWhite,
                    Modus = modus,
                    MatchLength = matchLength,
                    PointsAwayPlayer = matchSession.PointsAway(playerId),
                    PointsAwayOpp = matchSession.PointsAway(GetOtherPlayerId(matchSession, playerId)),
                    BotLevel = matchSession.BotLevel,
                    TurnNumber = gameSession.TurnNumber,
                };

                try
                {
                    var result = await _httpClient.GetCubeEvalAsync(parameters, cancellationToken);
                    var cubeAction = result.Payload;
                    return cubeAction.ShouldTake == CubeAction.Take;
                }
                catch (Exception)
                {
                    // debugging purposes only
                    throw;
                }
            }
            catch (Exception)
            {
                // debugging purposes only
                throw;
            }
        }

        // <inheritdoc />
        public async Task<bool> ShouldOfferDouble(
            IMatchSessionModel matchSession,
            Guid playerId,
            CancellationToken cancellationToken)
        {
            try
            {
                var gameSession = matchSession.GetGameSession(matchSession.GameRound);
                if (gameSession == null)
                    throw new InvalidOperationException($"No game session exists for round {matchSession.GameRound}.");

                var modus = gameSession.Modus;

                // bot plays with black checkers
                var isWhite = IsWhite(matchSession, playerId);
                var boardContract = gameSession.BoardModel.ToContract(false);

                var matchLength = matchSession.Type.GetMaxPoints();
                EvalCubeRequestContract parameters = new EvalCubeRequestContract
                {
                    Board = boardContract,
                    IsWhite = isWhite,
                    Modus = modus,
                    MatchLength = matchLength,
                    PointsAwayPlayer = matchSession.PointsAway(playerId),
                    PointsAwayOpp = matchSession.PointsAway(GetOtherPlayerId(matchSession, playerId)),
                    BotLevel = matchSession.BotLevel,
                    TurnNumber = gameSession.TurnNumber,
                };

                try
                {
                    var result = await _httpClient.GetCubeEvalAsync(parameters, cancellationToken);
                    var cubeAction = result.Payload;
                    return cubeAction.ShouldOffer == CubeAction.Double;
                }
                catch (Exception)
                {
                    // debugging purposes only
                    throw;
                }
            }
            catch (Exception)
            {
                // debugging purposes only
                throw;
            }
        }

        private static bool IsTimeout(Exception exception, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            return exception is TimeoutException
                or TaskCanceledException
                or HttpRequestException { InnerException: TimeoutException };
        }

        private static bool IsWhite(IMatchSessionModel matchSession, Guid playerId)
        {
            if (matchSession.Player1.Id.Equals(playerId))
            {
                return true;
            }
            else if (matchSession.Player2.Id.Equals(playerId))
            {
                return false;
            }
            throw new InvalidOperationException("Player is not part of this match session.");
        }

        private static Guid GetOtherPlayerId(IMatchSessionModel matchSession, Guid callingPlayerId)
        {
            if (matchSession.Player1.Id.Equals(callingPlayerId))
            {
                return matchSession.Player2.Id;
            }
            if (matchSession.Player2.Id.Equals(callingPlayerId))
            {
                return matchSession.Player1.Id;
            }
            throw new InvalidOperationException("The calling player is not part of the match session.");
        }
    }
}
