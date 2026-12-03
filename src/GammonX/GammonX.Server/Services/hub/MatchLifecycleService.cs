using GammonX.Models.Enums;
using GammonX.Models.Contracts;

using GammonX.Server.Contracts;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Bot;
using GammonX.Server.Queue;

using Serilog;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Runs match transitions and publishes their results for hub commands and host-owned deadlines.
    /// </summary>
    internal sealed partial class MatchLifecycleService(
        ICancellationTokenService _cancellationTokenService,
        ITurnDeadlineRegistration _turnRegistrations,
        IMatchmakingService _matchmakingService,
        IMatchSessionRepository _matchRepository,
        LobbyCleanupService _lobbyCleanup,
        IPlayerConnectionRepository _playerConnectionRepository,
        IWorkQueueService _workQueue,
        IMatchEventDelivery _events,
        TimeProvider _timeProvider,
        BotTurnRecoveryService _botRecovery,
        [FromKeyedServices(WellKnownBotServices.Mars)] IBotService? botService = null,
        IHostApplicationLifetime? lifetime = null) : IHostedService, IDisposable
    {
        internal async Task SendGameState(string serverEventName, IMatchSessionModel matchSession, CancellationToken cancellationToken = default)
        {
            var gameSessionPlayer1 = matchSession.GetGameState(matchSession.Player1.Id);
            var player1Contract = new EventResponseContract<EventGameStatePayload>(serverEventName, gameSessionPlayer1);
            await _events.SendToClientAsync(matchSession.Player1.ConnectionId, serverEventName, player1Contract, cancellationToken);

            if (!matchSession.Player2.IsBot)
            {
                var gameSessionPlayer2 = matchSession.GetGameState(matchSession.Player2.Id);
                var player2Contract = new EventResponseContract<EventGameStatePayload>(serverEventName, gameSessionPlayer2);
                await _events.SendToClientAsync(matchSession.Player2.ConnectionId, serverEventName, player2Contract, cancellationToken);
            }
        }

        internal async Task SendMatchState(IMatchSessionLease matchLock, string serverEventName, IMatchSessionModel match)
        {
            try
            {
                if (matchLock is not IDistributedMatchSessionLease)
                {
                    await EnqueueResultsForProcessingAsync(match, serverEventName);
                }

                var payloadPlayer1 = match.ToPayload(match.Player1.Id);
                payloadPlayer1.AppendRatingUrl(match.Player1.Id, serverEventName);
                var contractPlayer1 = new EventResponseContract<EventMatchStatePayload>(serverEventName, payloadPlayer1);
                await _events.SendToClientAsync(match.Player1.ConnectionId, serverEventName, contractPlayer1, _shutdown.Token);

                if (!match.Player2.IsBot)
                {
                    var payloadPlayer2 = match.ToPayload(match.Player2.Id);
                    payloadPlayer2.AppendRatingUrl(match.Player2.Id, serverEventName);
                    var contractPlayer2 = new EventResponseContract<EventMatchStatePayload>(serverEventName, payloadPlayer2);
                    await _events.SendToClientAsync(match.Player2.ConnectionId, serverEventName, contractPlayer2, _shutdown.Token);
                }
            }
            finally
            {
                if (serverEventName.Equals(ServerEventTypes.GameEndedEvent))
                {
                    // we do not know for sure which turn it was, so we cancel all active turn timers
                    CancelTimersFor(match.Id, CancellationTokenCategory.Turn);
                    // we set a timeout for the players to start the next game
                    await StartTurnTimerAsync(match, match.Player1.Id);
                    if (!matchLock.IsBotPlayer(match.Player2.Id))
                    {
                        await StartTurnTimerAsync(match, match.Player2.Id);
                    }
                }
                // Completed matches must not remain stored when publication or notification fails.
                else if (serverEventName.Equals(ServerEventTypes.MatchEndedEvent))
                {
                    await CleanUpMatchAsync(matchLock, match, ConstructGroupName(match.Id), _shutdown.Token, terminalCommitted: true);
                }
            }
        }

        internal async Task<bool> CleanUpMatchAsync(
            IMatchSessionLease matchLock,
            IMatchSessionModel match,
            string groupName,
            CancellationToken cancellationToken = default,
            bool terminalCommitted = false,
            Func<Task>? onRetirement = null)
        {
            var durable = matchLock is IDistributedMatchSessionLease;
            if (!durable || !terminalCommitted)
            {
                if (match.StartedAt == null)
                {
                    return await _lobbyCleanup.TryCleanupUnstartedAsync(match.Id, matchLock, cancellationToken);
                }

                if (durable && !await matchLock.TryRemoveAsync())
                {
                    return false;
                }
            }

            CancelTimersFor(match.Id, CancellationTokenCategory.BotRecovery);
            
            try
            {
                if (onRetirement != null)
                {
                    try
                    {
                        await onRetirement();
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Unable to send the retirement reason for match {matchId}.", match.Id);
                    }
                }

                try
                {
                    var response = new EventResponseContract<EmptyEventPayload>(ServerEventTypes.ForceDisconnectEvent, new EmptyEventPayload());
                    await _events.SendToGroupAsync(groupName, ServerEventTypes.ForceDisconnectEvent, response, cancellationToken);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Unable to notify completed match {matchId}.", match.Id);
                }

                foreach (var player in new[] { match.Player1, match.Player2 })
                {
                    if (!player.IsBot && !string.IsNullOrEmpty(player.ConnectionId))
                    {
                        try
                        {
                            await _events.RemoveFromGroupAsync(player.ConnectionId, groupName, cancellationToken);
                        }
                        catch (Exception ex)
                        {
                            Log.Warning(ex, "Unable to remove a connection from completed match {matchId}.", match.Id);
                        }
                    }
                }
            }
            finally
            {
                CancelTimersFor(match.Id, CancellationTokenCategory.Turn);
                CancelTimersFor(match.Id, CancellationTokenCategory.Disconnect);
                if (!durable)
                {
                    await _matchmakingService.RemoveLobbyAsync(match.Id);
                    await matchLock.TryRemoveAsync();

                    foreach (var player in new[] { match.Player1, match.Player2 })
                    {
                        if (!player.IsBot)
                        {
                            _playerConnectionRepository.TryRemove(player.Id);
                            await _matchmakingService.ReleaseParticipationAsync(player.Id, match.Id);
                        }
                    }
                }
            }

            return true;
        }

        private async Task EnqueueResultsForProcessingAsync(IMatchSessionModel match, string serverEventName)
        {
            try
            {
                var enqueueExceptions = new List<Exception>();
                if (serverEventName.Equals(ServerEventTypes.GameEndedEvent))
                {
                    try
                    {
                        var gameRound = GetLastConcludedGameRoundIndex(match);
                        var gameRecords = match.ToRecords(gameRound);
                        await _workQueue.EnqueueGameResultAsync(gameRecords, _shutdown.Token);
                    }
                    catch (Exception e)
                    {
                        Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_GAME_RESULT_ERROR", $"An error occurred while enqueuing the game result for match {match.Id}.");
                        enqueueExceptions.Add(e);
                    }
                }
                else if (serverEventName.Equals(ServerEventTypes.MatchEndedEvent))
                {
                    try
                    {
                        // we have to enqueue the last game of the match as well
                        var gameRound = GetLastConcludedGameRoundIndex(match);
                        var gameRecords = match.ToRecords(gameRound);
                        await _workQueue.EnqueueGameResultAsync(gameRecords, _shutdown.Token);
                    }
                    catch (Exception e)
                    {
                        Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_GAME_RESULT_ERROR", $"An error occurred while enqueuing the game result for match {match.Id}.");
                        enqueueExceptions.Add(e);
                    }

                    // we fetch the match records and their related games and histories once
                    var matchRecords = match.ToRecords();

                    try
                    {
                        // we process the match result
                        await _workQueue.EnqueueMatchResultAsync(matchRecords, _shutdown.Token);
                    }
                    catch (Exception e)
                    {
                        Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_MATCH_RESULT_ERROR", $"An error occurred while enqueuing the match result for match {match.Id}.");
                        enqueueExceptions.Add(e);
                    }
                    try
                    {
                        // we update the player stats based on the match result
                        await _workQueue.EnqueueStatProcessingAsync(matchRecords, _shutdown.Token);
                    }
                    catch (Exception e)
                    {
                        Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_STAT_PROCESSING_ERROR", $"An error occurred while enqueuing the stat processing for match {match.Id}.");
                        enqueueExceptions.Add(e);
                    }
                    // we update the player rating based on the match result if a ranked was played
                    if (match.Modus == MatchModus.Ranked)
                    {
                        try
                        {
                            await _workQueue.EnqueueRatingProcessingAsync(matchRecords, _shutdown.Token);
                        }
                        catch (Exception e)
                        {
                            Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_RATING_PROCESSING_ERROR", $"An error occurred while enqueuing the rating processing for match {match.Id}.");
                            enqueueExceptions.Add(e);
                        }
                    }
                }

                if (enqueueExceptions.Count != 0)
                {
                    throw new AggregateException("One or more errors occurred while enqueuing work tasks.", enqueueExceptions);
                }
            }
            catch (OperationCanceledException)
            {
                Log.Logger.Error("Code {errorCode} :: Message {errorMessage}", "PROCESS_MATCH_RESULT_ERROR", $"The processing of match {match.Id} was cancelled.");
            }
            catch (Exception e)
            {
                // TODO: Failed publication can permanently lose a rating update.
                // TODO: Implement a peristent outbox pattern for guaranteed delivery
                var groupName = ConstructGroupName(match.Id);
                await SendErrorEventToGroupAsync("PROCESS_MATCH_RESULT_ERROR", "An error occurred while processing the match result. Some match data may be lost.", groupName, e, _shutdown.Token);
            }
        }

        private static int GetLastConcludedGameRoundIndex(IMatchSessionModel match)
        {
            var gameSessions = match.GetGameSessions().ToList();
            gameSessions.Reverse();
            var lastConcludedGame = gameSessions.First(gr => gr != null && gr.Result.IsConcluded);
            return match.GetGameSessions().ToList().IndexOf(lastConcludedGame) + 1;
        }

        private async Task SendErrorEventToGroupAsync(
            string errorCode,
            string message,
            string groupName,
            Exception? exception = null,
            CancellationToken cancellationToken = default)
        {
            var unWrappedException = UnWrapAggregateException(exception);
            var payload = new EventErrorPayload(errorCode, message, unWrappedException, ServerCommands.GameStateCommand, ServerCommands.MatchStateCommand);
            var contract = new EventResponseContract<EventErrorPayload>(ServerEventTypes.ErrorEvent, payload);
            await _events.SendToGroupAsync(groupName, ServerEventTypes.ErrorEvent, contract, cancellationToken);
            Log.Logger.Error(unWrappedException, "Code {errorCode} :: Message {errorMessage}", errorCode, message);
        }

        internal static Exception? UnWrapAggregateException(Exception? ex)
        {
            if (ex is AggregateException aggregateException)
            {
                return aggregateException.Flatten().InnerExceptions.FirstOrDefault() ?? aggregateException;
            }
            return ex;
        }

        internal static string ConstructGroupName(Guid matchId)
        {
            return $"match_{matchId}";
        }

        internal static CancellationTokenKey ConstructTokenKey(Guid playerId, Guid matchId, CancellationTokenCategory category)
        {
            return new CancellationTokenKey
            {
                PlayerId = playerId,
                MatchId = matchId,
                Category = category
            };
        }
    }
}
