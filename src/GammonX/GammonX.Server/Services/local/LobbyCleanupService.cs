using GammonX.Models.Contracts;

using GammonX.Server.Contracts;
using GammonX.Server.Models;

using Serilog;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Removes abandoned pre-start lobbies without producing competitive results.
    /// </summary>
    /// <param name="matchmaking">The matchmaking service that owns the lobbies.</param>
    /// <param name="matches">The match session repository providing the match-state leases.</param>
    /// <param name="connections">The player connection repository.</param>
    /// <param name="timers">The service managing the match timers.</param>
    /// <param name="events">The delivery of match events to the players.</param>
    /// <param name="options">
    /// The cleanup options; <c>null</c> uses <see cref="LobbyCleanupOptions.DefaultTimeout"/> as the time budget of one pass.
    /// </param>
    public sealed class LobbyCleanupService(
        IMatchmakingService matchmaking,
        IMatchSessionRepository matches,
        IPlayerConnectionRepository connections,
        ICancellationTokenService timers,
        IMatchEventDelivery events,
        LobbyCleanupOptions? options = null)
    {
        private readonly TimeSpan _cleanupTimeout = options?.Timeout ?? LobbyCleanupOptions.DefaultTimeout;

        private const int CancelAttempts = 3;

        /// <summary>
        /// Expires old lobbies within one time budget per pass. Busy lobbies are retried on the next pass.
        /// </summary>
        /// <param name="mode">Matchmaking service whose lobbies will be checked.</param>
        /// <param name="utcNow">UTC time used to determine whether a lobby has expired.</param>
        /// <param name="cancellationToken">Cancels the pass when the worker stops.</param>
        public async Task CleanupExpiredAsync(IMatchmakingService mode, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_cleanupTimeout);

            try
            {
                // A busy match must not prevent other expired lobbies from releasing their players.
                var expired = await mode.FindExpiredLobbiesAsync(utcNow, deadline.Token);
                await Task.WhenAll(expired.TakeWhile(_ => !deadline.IsCancellationRequested)
                    .Select(matchId => CleanupLobbyAsync(matchId, utcNow, deadline.Token)));

                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                Log.Debug("Expired lobby cleanup reached its time budget of {CleanupTimeout}.", _cleanupTimeout);
            }
        }

        private async Task CleanupLobbyAsync(Guid matchId, DateTime utcNow, CancellationToken cancellationToken)
        {
            await using var lease = await matches.AcquireStateAsync(matchId, cancellationToken);
            if (lease.HasStarted())
            {
                if (lease is not IDistributedMatchSessionLease &&
                    await matchmaking.FindLobbyAsync(matchId, cancellationToken) is { } startedLobby &&
                    utcNow - startedLobby.CreatedAtUtc >= MatchLobby.StartTimeout)
                {
                    await matchmaking.RemoveLobbyAsync(matchId, cancellationToken: cancellationToken);
                }

                return;
            }

            await TryCleanupUnstartedAsync(matchId, lease, cancellationToken, utcNow);
        }

        /// <summary>
        /// Removes pre-start state while the caller holds the specified matchs lease.
        /// </summary>
        /// <returns>
        /// True if an unstarted lobby or session was removed; false if absent or started.
        /// </returns>
        public Task<bool> TryCleanupUnstartedAsync(Guid matchId, IMatchSessionLease lease)
        {
            return TryCleanupUnstartedAsync(matchId, lease, CancellationToken.None);
        }

        /// <summary>
        /// Abandons an unstarted match because one of its participants cancelled before the start. Like lobby expiry,
        /// this releases both players' reservations and force-disconnects connected participants.
        /// </summary>
        /// <param name="matchId">The match to abandon.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>
        /// True if the match was abandoned or was already gone; false if it has started and must be resigned instead.
        /// </returns>
        /// <exception cref="InvalidOperationException">The lobby kept changing concurrently and could not be removed.</exception>
        public async Task<bool> TryCancelUnstartedAsync(Guid matchId, CancellationToken cancellationToken = default)
        {
            for (var attempt = 0; attempt < CancelAttempts; attempt++)
            {
                await using var lease = await matches.AcquireStateAsync(matchId, cancellationToken);
                if (lease.HasStarted())
                {
                    return false;
                }

                if (await TryCleanupUnstartedAsync(matchId, lease, cancellationToken))
                {
                    return true;
                }

                // Expiry or the opponent's cancel may have removed everything in the meantime.
                var alreadyRemoved = lease.Get() == null && await matchmaking.FindLobbyAsync(matchId, cancellationToken) == null;
                if (alreadyRemoved)
                {
                    return true;
                }

                // A distributed removal fails when another server committed first; retry from fresh state.
            }

            throw new InvalidOperationException("The match lobby changed concurrently. Try cancelling again.");
        }

        internal async Task<bool> TryCleanupUnstartedAsync(Guid matchId, IMatchSessionLease lease, CancellationToken cancellationToken, DateTime? expiredAtUtc = null)
        {
            var match = lease.Get();
            if (match?.StartedAt != null)
            {
                return false;
            }

            var lobby = await matchmaking.FindLobbyAsync(matchId, cancellationToken);
            if (lobby == null && (match == null || expiredAtUtc.HasValue))
            {
                return false;
            }

            // Include lobby participants who never joined the session. Bots are shared profiles.
            var playerIds = new[] { lobby?.Player1.Id, lobby?.Player2?.Id, match?.Player1.Id, match?.Player2.Id }
                .Where(id => id.HasValue && id.Value != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
            var players = playerIds
                .Select(connections.Get).OfType<PlayerConnection>()
                .Where(player => !player.IsBot)
                .Select(player => (player.Id, player.ConnectionId))
                .ToArray();

            var groupName = $"match_{matchId}";

            if (lease is IDistributedMatchSessionLease durable)
            {
                if (!await durable.TryAbandonLobbyAsync(expiredAtUtc))
                {
                    return false;
                }
            }
            else
            {
                if (lobby != null && !await matchmaking.RemoveLobbyAsync(matchId, release: true, expiredAtUtc, cancellationToken))
                {
                    return false;
                }

                await lease.TryRemoveAsync();
            }
            timers.CancelForMatch(matchId, CancellationTokenCategory.Turn);
            timers.CancelForMatch(matchId, CancellationTokenCategory.Disconnect);

            foreach (var player in players)
            {
                if (await matches.GetPlayersMatchAsync(player.Id, cancellationToken) == null &&
                    !await matchmaking.HasPendingParticipationAsync(player.Id, cancellationToken))
                {
                    connections.TryRemove(player.Id, player.ConnectionId);
                }
            }

            if (lobby == null && lease is not IDistributedMatchSessionLease)
            {
                foreach (var playerId in playerIds)
                {
                    await matchmaking.ReleaseParticipationAsync(playerId, matchId, cancellationToken);
                }
            }

            // Cleanup must complete even if a client cannot receive its final notification.
            try
            {
                var response = new EventResponseContract<EmptyEventPayload>(ServerEventTypes.ForceDisconnectEvent, new EmptyEventPayload());
                await events.SendToGroupAsync(groupName, ServerEventTypes.ForceDisconnectEvent, response, cancellationToken).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Unable to notify expired lobby {matchId}.", matchId);
            }

            foreach (var player in players)
            {
                if (!string.IsNullOrEmpty(player.ConnectionId))
                {
                    try
                    {
                        await events.RemoveFromGroupAsync(player.ConnectionId, groupName, cancellationToken).WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Unable to remove a connection from expired lobby {matchId}.", matchId);
                    }
                }
            }
            return true;
        }
    }
}
