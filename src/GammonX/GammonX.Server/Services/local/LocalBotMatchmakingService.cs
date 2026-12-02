using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
	// <inheritdoc />
	internal sealed class LocalBotMatchmakingService : LocalMatchmakingServiceBase
	{
		// <inheritdoc />
        public override MatchModus Modus => MatchModus.Bot;

		public LocalBotMatchmakingService(IPlayerConnectionRepository playerConnectionRepository, LocalMatchParticipation? participation = null)
			: base(playerConnectionRepository, participation)
		{
			// pass
		}

		// <inheritdoc />
		public override Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
		{
			if (queueKey.MatchModus != MatchModus.Bot)
			{
				throw new InvalidOperationException("match modus must be of type normal in order to join this queue");
			}

			if (queueKey.BotLevel == BotLevel.Unknown || !Enum.IsDefined(queueKey.BotLevel))
			{
				throw new InvalidOperationException("bot level must be specified in order to join this queue");
			}

			var ticket = new LobbyTicket(Guid.NewGuid(), playerId, queueKey, DateTime.UtcNow, 0);
			return Task.FromResult(Participation.Join(ticket, () =>
            {
                var player = _playerConnectionRepository.GetOrCreate(playerId);
                AddMatchLobby(new MatchLobby(Guid.NewGuid(), queueKey, player), ticket);
            }));
		}

		// <inheritdoc />
		public override Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
		{
			return Task.CompletedTask;
		}
	}
}
