using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
	// <inheritdoc />
	internal class LocalCompositeMatchmakingService : LocalMatchmakingServiceBase
	{
		private readonly Dictionary<MatchModus, LocalMatchmakingServiceBase> _services;

		// <inheritdoc />
        public override MatchModus Modus => MatchModus.Unknown;

		// <inheritdoc />
        public override int LobbyCount => _services.Values.Sum(service => service.LobbyCount);

		public LocalCompositeMatchmakingService(IServiceProvider serviceProvider, IPlayerConnectionRepository playerConnectionRepository)
			: base(playerConnectionRepository)
		{
			_services = new Dictionary<MatchModus, LocalMatchmakingServiceBase>();
			foreach (var matchModus in Enum.GetValues(typeof(MatchModus)))
			{
				var service = serviceProvider.GetRequiredKeyedService<LocalMatchmakingServiceBase>(matchModus);
				_services.Add((MatchModus)matchModus, service);
			}
		}

		internal LocalCompositeMatchmakingService(IPlayerConnectionRepository playerConnectionRepository)
			: base(playerConnectionRepository)
		{
            _services = new Dictionary<MatchModus, LocalMatchmakingServiceBase>();
        }

		// <inheritdoc />
        public override async ValueTask<LobbyTicket?> FindPendingAsync(Guid playerId, Guid queueId, bool renew, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindPendingAsync(playerId, queueId, renew, cancellationToken) is { } ticket)
                {
                    return ticket;
                }
            }
            return null;
        }

		// <inheritdoc />
        public override async ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindParticipantMatchAsync(playerId, ticketOrMatchId, cancellationToken) is Guid matchId)
                {
                    return matchId;
                }
            }
            return null;
        }

		// <inheritdoc />
		public override async Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
		{
			return await _services[queueKey.MatchModus].JoinQueueAsync(playerId, queueKey, cancellationToken);

		}

		// <inheritdoc />
		public override Task<bool> LeaveQueueAsync(LobbyTicket ticket, CancellationToken cancellationToken = default)
		{
			var service = _services[ticket.QueueKey.MatchModus];
			return service.LeaveQueueAsync(ticket, cancellationToken);
		}

		// <inheritdoc />
		public override async Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
		{
			foreach (var service in _services)
			{
				await service.Value.MatchQueuedPlayersAsync(cancellationToken);
			}
		}

		// <inheritdoc />
		public override bool TryFindTicket(Guid queueId, out LobbyTicket? ticket)
		{
			foreach (var service in _services.Values)
			{
				if (service.TryFindTicket(queueId, out ticket))
				{
					return true;
				}
			}
			ticket = null;
			return false;
		}

		// <inheritdoc />
		public override bool TryFindMatchLobby(Guid matchId, out MatchLobby? matchLobby)
		{
			foreach (var service in _services)
			{
				if (service.Value.TryFindMatchLobby(matchId, out matchLobby))
				{
					return true;
				}
			}
			matchLobby = null;
			return false;
		}

		// <inheritdoc />
		public override async ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                await mode.ReleaseParticipationAsync(playerId, matchId, cancellationToken);
            }
        }

        // <inheritdoc />
        public override async ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindLobbyAsync(matchOrTicketId, cancellationToken) is { } lobby)
                {
                    return lobby;
                }
            }
            return null;
        }

        // <inheritdoc />
        public override async ValueTask<bool> RemoveLobbyAsync(Guid matchId, bool release = false, DateTime? expiredAtUtc = null, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.RemoveLobbyAsync(matchId, release, expiredAtUtc, cancellationToken))
                {
                    return true;
                }
            }
            return false;
        }

        // <inheritdoc />
        public override async ValueTask<bool> HasPendingParticipationAsync(Guid playerId, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.HasPendingParticipationAsync(playerId, cancellationToken))
                {
                    return true;
                }
            }
            return false;
        }

        // <inheritdoc />
        public override async ValueTask ExpireTicketsAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            foreach (var mode in _services.Values)
            {
                await mode.ExpireTicketsAsync(timeout, cancellationToken);
            }
        }

        // <inheritdoc />
        public override async ValueTask<Guid[]> FindExpiredLobbiesAsync(DateTime utcNow, CancellationToken cancellationToken)
        {
            var expired = new List<Guid>();
            foreach (var mode in _services.Values)
            {
                expired.AddRange(await mode.FindExpiredLobbiesAsync(utcNow, cancellationToken));
            }
            return expired.ToArray();
        }

		// <inheritdoc />
        public override bool TryRemoveMatchLobby(Guid matchId)
		{
			foreach (var service in _services)
			{
				if (service.Value.TryRemoveMatchLobby(matchId))
				{
					return true;
				}
			}
			return false;
		}

        // <inheritdoc />
        public override MatchLobby[] GetMatchLobbies()
        {
            return _services.Values.SelectMany(service => service.GetMatchLobbies()).ToArray();
        }

        // <inheritdoc />
        public override LobbyTicket[] GetTickets()
		{
            return _services.Values.SelectMany(service => service.GetTickets()).ToArray();
        }

        internal void AddService(MatchModus modus, LocalMatchmakingServiceBase service)
		{
			_services.Add(modus, service);
        }
    }
}
