using GammonX.Models.Enums;
using GammonX.Models.Contracts;

using GammonX.Server.Analysis;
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
        ICancellationTokenService cancellationTokenService,
        ITurnDeadlineRegistration turnRegistrations,
        IMatchmakingService matchmakingService,
        IMatchSessionRepository matchRepository,
        LobbyCleanupService lobbyCleanup,
        IPlayerConnectionRepository playerConnectionRepository,
        IWorkQueueService workQueue,
        IMatchEventDelivery events,
        TimeProvider timeProvider,
        BotTurnRecoveryService botRecovery,
        AnalysisWorker analysisWorker,
        [FromKeyedServices(WellKnownBotServices.Mars)] IBotService? botService = null,
        IHostApplicationLifetime? lifetime = null) : IHostedService, IDisposable
    {
        internal async Task SendGameState(string serverEventName, IMatchSessionModel matchSession, CancellationToken cancellationToken = default)
        {
            var gameSessionPlayer1 = matchSession.GetGameState(matchSession.Player1.Id);
            var player1Contract = new EventResponseContract<EventGameStatePayload>(serverEventName, gameSessionPlayer1);
            await events.SendToClientAsync(matchSession.Player1.ConnectionId, serverEventName, player1Contract, cancellationToken);

            if (!matchSession.Player2.IsBot)
            {
                var gameSessionPlayer2 = matchSession.GetGameState(matchSession.Player2.Id);
                var player2Contract = new EventResponseContract<EventGameStatePayload>(serverEventName, gameSessionPlayer2);
                await events.SendToClientAsync(matchSession.Player2.ConnectionId, serverEventName, player2Contract, cancellationToken);
            }
        }

        internal async Task SendMatchState(IMatchSessionLease matchLock, string serverEventName, IMatchSessionModel match)
        {
            try
            {
                var analysisRoute = PrepareAnalysis(match, serverEventName);
                if (matchLock is not IDistributedMatchSessionLease)
                {
                    await EnqueueResultsForProcessingAsync(match, serverEventName);
                }

                await SendToPlayerAsync(match.Player1);

                if (!match.Player2.IsBot)
                {
                    await SendToPlayerAsync(match.Player2);
                }

                async Task SendToPlayerAsync(MatchPlayerModel player)
                {
                    var payload = match.ToPayload(player.Id);
                    payload.AppendRatingUrl(player.Id, serverEventName);
                    if (analysisRoute != null)
                    {
                        payload.AnalysisUrl = $"{analysisRoute}&playerId={player.Id}";
                    }

                    var contract = new EventResponseContract<EventMatchStatePayload>(serverEventName, payload);
                    await events.SendToClientAsync(player.ConnectionId, serverEventName, contract, _shutdown.Token);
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

        private string? PrepareAnalysis(IMatchSessionModel match, string serverEventName)
        {
            var matchEnded = serverEventName == ServerEventTypes.MatchEndedEvent;
            if (!matchEnded && serverEventName != ServerEventTypes.GameEndedEvent)
            {
                return null;
            }

            var game = match.GetGameSession(match.GameRound);
            if (game == null || !game.Result.IsConcluded)
            {
                return null;
            }

            QueueGameAnalysis(match, game.Id, matchEnded);
            return matchEnded
                ? $"api/analysis/matches/{match.Id}/summary?waitForHistory=true"
                : $"api/analysis/matches/{match.Id}/games/{game.Id}/summary?waitForHistory=true";
        }

        private void QueueGameAnalysis(IMatchSessionModel match, Guid gameId, bool matchEnded)
        {
            try
            {
                var job = GameAnalysisJob.FromSession(match, gameId);
                if (job != null)
                {
                    var snapshot = matchEnded ? new MatchEndSnapshot(match) : null;
                    analysisWorker.TryEnqueueGame(job, snapshot);
                }
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Preparing analysis for game {GameId} of match {MatchId} failed.", gameId, match.Id);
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
                    return await lobbyCleanup.TryCleanupUnstartedAsync(match.Id, matchLock, cancellationToken);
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
                    await events.SendToGroupAsync(groupName, ServerEventTypes.ForceDisconnectEvent, response, cancellationToken);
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
                            await events.RemoveFromGroupAsync(player.ConnectionId, groupName, cancellationToken);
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
                    await matchmakingService.RemoveLobbyAsync(match.Id);
                    await matchLock.TryRemoveAsync();

                    foreach (var player in new[] { match.Player1, match.Player2 })
                    {
                        if (!player.IsBot)
                        {
                            playerConnectionRepository.TryRemove(player.Id);
                            await matchmakingService.ReleaseParticipationAsync(player.Id, match.Id);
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
                        await workQueue.EnqueueGameResultAsync(gameRecords, _shutdown.Token);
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
                        await workQueue.EnqueueGameResultAsync(gameRecords, _shutdown.Token);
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
                        await workQueue.EnqueueMatchResultAsync(matchRecords, _shutdown.Token);
                    }
                    catch (Exception e)
                    {
                        Log.Logger.Error(e, "Code {errorCode} :: Message {errorMessage}", "ENQUEUE_MATCH_RESULT_ERROR", $"An error occurred while enqueuing the match result for match {match.Id}.");
                        enqueueExceptions.Add(e);
                    }
                    try
                    {
                        // we update the player stats based on the match result
                        await workQueue.EnqueueStatProcessingAsync(matchRecords, _shutdown.Token);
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
                            await workQueue.EnqueueRatingProcessingAsync(matchRecords, _shutdown.Token);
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
                // TODO: Implement a persistent outbox pattern for guaranteed delivery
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
            await events.SendToGroupAsync(groupName, ServerEventTypes.ErrorEvent, contract, cancellationToken);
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
