using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
	// <inheritdoc />
	internal class LocalUnknownMatchmakingService : LocalMatchmakingServiceBase
	{
		// <inheritdoc />
		public override MatchModus Modus => MatchModus.Unknown;

		public LocalUnknownMatchmakingService(IPlayerConnectionRepository playerConnectionRepository)
			: base(playerConnectionRepository)
		{
			// pass
		}

		// <inheritdoc />
		public override Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
		{
			throw new InvalidOperationException("Cannot join a match for a unknown modus.");
		}

		// <inheritdoc />
		public override Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
		{
			throw new InvalidOperationException("Cannot create a match for a unknown modus.");
		}
	}
}
