using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
	// <inheritdoc />
	internal class CompositeMatchmakingService : MatchmakingServiceBaseImpl
	{
		private readonly Dictionary<MatchModus, IMatchmakingService> _services;

		private readonly IServiceProvider? _serviceProvider;

		// <inheritdoc />
        public override MatchModus Modus => MatchModus.Unknown;

		// <inheritdoc />
        public override int LobbyCount => _services.Values.Sum(service => service.LobbyCount);

		public CompositeMatchmakingService(IServiceProvider serviceProvider, IPlayerConnectionRepository playerConnectionRepository)
			: base(playerConnectionRepository)
		{
			_serviceProvider = serviceProvider;
			_services = new Dictionary<MatchModus, IMatchmakingService>();
			foreach (var matchModus in Enum.GetValues(typeof(MatchModus)))
			{
				var service = serviceProvider.GetRequiredKeyedService<IMatchmakingService>(matchModus);
				_services.Add((MatchModus)matchModus, service);
			}
		}

		internal CompositeMatchmakingService(IPlayerConnectionRepository playerConnectionRepository)
			: base(playerConnectionRepository)
		{
			_serviceProvider = null;
            _services = new Dictionary<MatchModus, IMatchmakingService>();
        }

		// <inheritdoc />
        public override async ValueTask<QueueEntry?> FindPendingAsync(Guid playerId, Guid queueId, bool renew)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindPendingAsync(playerId, queueId, renew) is { } entry)
                {
                    return entry;
                }
            }
            return null;
        }

		// <inheritdoc />
        public override async ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindParticipantMatchAsync(playerId, ticketOrMatchId) is Guid matchId)
                {
                    return matchId;
                }
            }
            return null;
        }

		// <inheritdoc />
		public override async Task<QueueEntry> JoinQueueAsync(Guid playerId, QueueKey queueKey)
		{
			var modus = queueKey.MatchModus;
			if (_serviceProvider != null)
			{
				var service = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(modus);
				return await service.JoinQueueAsync(playerId, queueKey);
			}
			else if (_services.TryGetValue(queueKey.MatchModus, out var service))
			{
                return await service.JoinQueueAsync(playerId, queueKey);
            }
			throw new InvalidOperationException("Use public constructor!");

		}

		// <inheritdoc />
		public override Task<bool> LeaveQueueAsync(QueueEntry entry)
		{
			var service = _services[entry.QueueKey.MatchModus];
			return service.LeaveQueueAsync(entry);
		}

		// <inheritdoc />
		public override async Task MatchQueuedPlayersAsync()
		{
			foreach (var service in _services)
			{
				await service.Value.MatchQueuedPlayersAsync();
			}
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
		public override async ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId)
        {
            foreach (var mode in _services.Values)
            {
                await mode.ReleaseParticipationAsync(playerId, matchId);
            }
        }

        // <inheritdoc />
        public override async ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.FindLobbyAsync(matchOrTicketId) is { } lobby)
                {
                    return lobby;
                }
            }
            return null;
        }

        // <inheritdoc />
        public override async ValueTask<bool> RemoveLobbyAsync(Guid matchId)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.RemoveLobbyAsync(matchId))
                {
                    return true;
                }
            }
            return false;
        }

        // <inheritdoc />
        public override async ValueTask<bool> HasPendingParticipationAsync(Guid playerId)
        {
            foreach (var mode in _services.Values)
            {
                if (await mode.HasPendingParticipationAsync(playerId))
                {
                    return true;
                }
            }
            return false;
        }

        // <inheritdoc />
        public override async ValueTask ExpireTicketsAsync(TimeSpan timeout)
        {
            foreach (var mode in _services.Values)
            {
                await mode.ExpireTicketsAsync(timeout);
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
        public override QueueEntry[] GetQueueEntries()
		{
            return _services.Values.SelectMany(service => service.GetQueueEntries()).ToArray();
        }

        internal void AddService(MatchModus modus, IMatchmakingService service)
		{
			_services.Add(modus, service);
        }
    }
}
