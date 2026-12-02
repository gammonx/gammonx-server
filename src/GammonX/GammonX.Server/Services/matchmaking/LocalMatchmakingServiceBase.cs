using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Models;

using System.Collections.Concurrent;

namespace GammonX.Server.Services
{
	// <inheritdoc />
	internal abstract class LocalMatchmakingServiceBase : IMatchmakingService
	{
		// TODO: extract the different queue dictionaries into dynamo db to make game server stateless
		
        /// <summary>
        /// Gets the matchmaking mode of this matchmaking service.
        /// </summary>
		public abstract MatchModus Modus { get; }

		protected readonly IPlayerConnectionRepository _playerConnectionRepository;

		/// <summary>
		/// Gets tickets grouped by the ticket id.
		/// </summary>
		protected readonly ConcurrentDictionary<Guid, LobbyTicket> _tickets = new();

		/// <summary>
		/// Gets ticket id queue grouped by different queue keys.
		/// </summary>
		protected readonly ConcurrentDictionary<QueueKey, ConcurrentQueue<Guid>> _modeQueues = new();

		/// <summary>
		/// Serializes lobby publication, queue cancellation and expiry for this mode.
		/// </summary>
		protected LocalMatchParticipation Participation { get; }

        private Lock _lobbyGate => Participation.Gate;

        private int _lobbyCount;

        /// <inheritdoc />
        public virtual int LobbyCount
        {
            get
            {
                lock (_lobbyGate)
                {
                    return _lobbyCount;
                }
            }
        }

		/// <summary>
		/// Contains match lobbies grouped by their match id and/or their queue id.
		/// May contain a matchlobby up to three times.
		/// </summary>
		private readonly Dictionary<Guid, (MatchLobby Lobby, Guid[] QueueIds)> _lobbiesById = new();

		// <inheritdoc />
		public abstract Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default);

		// <inheritdoc />
		public virtual Task<bool> LeaveQueueAsync(LobbyTicket ticket, CancellationToken cancellationToken = default)
		{
			lock (_lobbyGate)
			{
				if (!_tickets.TryGetValue(ticket.Id, out var current) || current.PlayerId != ticket.PlayerId)
                {
                    return Task.FromResult(false);
                }
                var live = DateTime.UtcNow - current.LastSeenUtc <= GammonX.Models.Contracts.LobbyRules.Inactivity;
                
                return Task.FromResult(RemovePending(ticket.Id) && live);
			}
		}

		public LocalMatchmakingServiceBase(IPlayerConnectionRepository playerConnectionRepository, LocalMatchParticipation? participation = null)
		{
			_playerConnectionRepository = playerConnectionRepository;
            Participation = participation ?? new LocalMatchParticipation();

		}

		// <inheritdoc />
		private bool RemovePending(Guid queueId)
        {
            if (!_tickets.TryRemove(queueId, out var ticket))
            {
                return false;
            }
            Participation.Release(ticket.PlayerId, ticket.Id);
            return true;
        }

        // <inheritdoc />
        public virtual ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId, CancellationToken cancellationToken = default)
        {
            Participation.Release(playerId, matchId);
            return ValueTask.CompletedTask;
        }

        // <inheritdoc />
        public virtual ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId, CancellationToken cancellationToken = default)
        {
            TryFindMatchLobby(matchOrTicketId, out var lobby);
            return ValueTask.FromResult(lobby);
        }

        // <inheritdoc />
        public virtual ValueTask<bool> RemoveLobbyAsync(Guid matchId, bool release = false, DateTime? expiredAtUtc = null, CancellationToken cancellationToken = default)
        {
            lock (_lobbyGate)
            {
                if (!_lobbiesById.TryGetValue(matchId, out var registration) ||
                    (expiredAtUtc.HasValue && expiredAtUtc.Value - registration.Lobby.CreatedAtUtc < MatchLobby.StartTimeout) ||
                    !TryRemoveMatchLobby(matchId))
                {
                    return ValueTask.FromResult(false);
                }
                if (release)
                {
                    Participation.Release(registration.Lobby.Player1.Id, matchId);
                    if (registration.Lobby.Player2 is { } second)
                    {
                        Participation.Release(second.Id, matchId);
                    }
                }
                return ValueTask.FromResult(true);
            }
        }

        // <inheritdoc />
        public virtual ValueTask<Guid[]> FindExpiredLobbiesAsync(DateTime utcNow, CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(GetMatchLobbies().TakeWhile(_ => !cancellationToken.IsCancellationRequested)
                .Where(lobby => utcNow - lobby.CreatedAtUtc >= MatchLobby.StartTimeout)
                .Select(lobby => lobby.MatchId).ToArray());
        }

        // <inheritdoc />
        public virtual ValueTask ExpireTicketsAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            CleanupExpiredTickets(timeout);
            return ValueTask.CompletedTask;
        }

        // <inheritdoc />
        public virtual ValueTask<bool> HasPendingParticipationAsync(Guid playerId, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(GetTickets().Any(ticket => ticket.PlayerId == playerId &&
                DateTime.UtcNow - ticket.LastSeenUtc <= GammonX.Models.Contracts.LobbyRules.Inactivity) ||
                GetMatchLobbies().Any(lobby => lobby.Player1.Id == playerId || lobby.Player2?.Id == playerId));
        }

        // <inheritdoc />
        public virtual ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(Participation.FindMatch(playerId, ticketOrMatchId, Modus));
        }

        // <inheritdoc />
        public virtual ValueTask<LobbyTicket?> FindPendingAsync(Guid playerId, Guid queueId, bool renew, CancellationToken cancellationToken = default)
        {
            lock (_lobbyGate)
            {
                if (!TryFindTicket(queueId, out var ticket) || ticket?.PlayerId != playerId)
                {
                    return ValueTask.FromResult<LobbyTicket?>(null);
                }
                if (DateTime.UtcNow - ticket.LastSeenUtc > GammonX.Models.Contracts.LobbyRules.Inactivity)
                {
                    RemovePending(queueId);
                    return ValueTask.FromResult<LobbyTicket?>(null);
                }
                if (renew)
                {
                    ticket.LastSeenUtc = DateTime.UtcNow;
                }
                return ValueTask.FromResult<LobbyTicket?>(ticket);
            }
        }

        // <inheritdoc />
        public void TouchTicket(Guid ticketId)
		{
			lock (_lobbyGate)
			{
				if (_tickets.TryGetValue(ticketId, out var ticket))
				{
					ticket.LastSeenUtc = DateTime.UtcNow;
				}
			}
		}

		// <inheritdoc />
		public void CleanupExpiredTickets(TimeSpan timeout)
		{
			var now = DateTime.UtcNow;
			foreach (var (queueId, ticket) in _tickets)
			{
				if (now - ticket.LastSeenUtc <= timeout)
				{
					continue;
				}

				lock (_lobbyGate)
				{
					if (now - ticket.LastSeenUtc > timeout)
					{
						RemovePending(queueId);
					}
				}
			}
		}

		// <inheritdoc />
		public abstract Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default);

		// <inheritdoc />
		public virtual bool TryFindTicket(Guid queueId, out LobbyTicket? ticket)
		{
			var found = _tickets.GetValueOrDefault(queueId);

			if (found == null)
			{
				ticket = null;
				return false;
			}

			ticket = found;
			return true;
		}

		// <inheritdoc />
		public virtual bool TryFindMatchLobby(Guid matchOrQueueId, out MatchLobby? matchLobby)
		{
            lock (_lobbyGate)
            {
                if (_lobbiesById.TryGetValue(matchOrQueueId, out var registration))
                {
                    matchLobby = registration.Lobby;
                    return true;
                }

                matchLobby = null;
                return false;
            }
		}

		// <inheritdoc />
		public virtual bool TryRemoveMatchLobby(Guid matchId)
		{
            lock (_lobbyGate)
            {
                if (!_lobbiesById.TryGetValue(matchId, out var registration) || registration.Lobby.MatchId != matchId)
                {
                    return false;
                }

                _lobbiesById.Remove(matchId);
                _lobbyCount--;

                foreach (var queueId in registration.QueueIds)
                {
                    _lobbiesById.Remove(queueId);
                }

                return true;
            }
		}

		// <inheritdoc />
		public virtual MatchLobby[] GetMatchLobbies()
		{
            lock (_lobbyGate)
            {
                return _lobbiesById.Values.Select(registration => registration.Lobby).DistinctBy(lobby => lobby.MatchId).ToArray();
            }
		}

        protected void AddMatchLobby(MatchLobby lobby, params LobbyTicket[] tickets)
        {
            var queueIds = tickets.Select(ticket => ticket.Id).ToArray();
            lock (_lobbyGate)
            {
                if (
					queueIds.Length == 0 || 
					_lobbiesById.ContainsKey(lobby.MatchId) || 
					queueIds.Contains(lobby.MatchId) ||
                    queueIds.Any(_lobbiesById.ContainsKey) ||
					queueIds.Distinct().Count() != queueIds.Length)
                {
                    throw new InvalidOperationException("The match lobby or one of its tickets is already registered.");
                }

                var registration = (lobby, queueIds);
				// we once add the matchlobby by its match id
                _lobbiesById.Add(lobby.MatchId, registration);
                _lobbyCount++;

                foreach (var ticket in tickets)
                {
                    Participation.Match(ticket, lobby.MatchId);
                }
                
				// we add the matchlobby by its two queue ids
				foreach (var queueId in queueIds)
                {
                    _lobbiesById.Add(queueId, registration);
                }
            }
        }

		// <inheritdoc />
		public virtual LobbyTicket[] GetTickets()
		{
			return _tickets.Values.ToArray();
		}

		protected virtual internal void Enqueue(LobbyTicket ticket)
		{
			_tickets[ticket.Id] = ticket;
			var modeQueue = _modeQueues.GetOrAdd(ticket.QueueKey, _ => new ConcurrentQueue<Guid>());
			modeQueue.Enqueue(ticket.Id);
		}

        protected void MatchQueuedTickets(QueueKey lobbyKey, LobbyTicket first, LobbyTicket? second = null)
        {
			// We expect the second ticket to be null in caase of a bot game
            LobbyTicket[] tickets = second == null ? [first] : [first, second];
            lock (_lobbyGate)
            {
                try
                {
                    // Cancellation or expiry can win after the matcher dequeues the IDs.
                    foreach (var ticket in tickets.Where(ticket => DateTime.UtcNow - ticket.LastSeenUtc > GammonX.Models.Contracts.LobbyRules.Inactivity))
                    {
                        RemovePending(ticket.Id);
                    }
                    if (tickets.Any(ticket => !_tickets.ContainsKey(ticket.Id)))
                    {
                        return;
                    }

					var matchId = Guid.NewGuid();
					var firstPlayer = _playerConnectionRepository.GetOrCreate(first.PlayerId);

                    var lobby = new MatchLobby(matchId, lobbyKey, firstPlayer);
                    
					if (second != null)
                    {
						var secondPlayer = _playerConnectionRepository.GetOrCreate(second.PlayerId);
                        lobby.Join(secondPlayer);
                    }
                    else
                    {
						var botPlayerId = WellKnownBotPlayers.GetBotPlayerId(lobbyKey.BotLevel);
                        var bot = _playerConnectionRepository.GetOrCreate(botPlayerId);
                        bot.SetConnectionId(WellKnownBotPlayers.ConnectionId);
                        lobby.Join(bot);
                    }

                    AddMatchLobby(lobby, tickets);

					// We remove the tickets only after the matchlobby was published
                    foreach (var ticket in tickets)
                    {
                        _tickets.TryRemove(ticket.Id, out _);
                    }
                }
                finally
                {
                    // A failed pairing must return every still-pending ID to its original queue.
                    foreach (var ticket in tickets)
                    {
                        if (_tickets.ContainsKey(ticket.Id))
                        {
                            _modeQueues[ticket.QueueKey].Enqueue(ticket.Id);
                        }
                    }
                }
            }
        }
	}
}
