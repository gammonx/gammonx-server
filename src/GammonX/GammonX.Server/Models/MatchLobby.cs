using GammonX.Models.Enums;

namespace GammonX.Server.Models
{
	public class MatchLobby
	{
        /// <summary>
		/// Maximum lifetime of a lobby before its first game starts.
		/// </summary>
        public static readonly TimeSpan StartTimeout = GammonX.Models.Contracts.LobbyRules.StartTimeout;

        /// <summary>
		/// Gets the creation time used for expiry, independent of polling or socket activity.
		/// </summary>
        public DateTime CreatedAtUtc { get; }

		/// <summary>Creates a pre-start lobby using its original creation instant.</summary>
		/// <param name="matchId">Published match identifier.</param>
		/// <param name="queueKey">Match rules and opponent settings.</param>
		/// <param name="player1">First participant.</param>
		/// <param name="createdAtUtc">Original UTC creation time for a restored lobby.</param>
		public MatchLobby(Guid matchId, QueueKey queueKey, PlayerConnection player1, DateTime? createdAtUtc = null)
		{
			CreatedAtUtc = createdAtUtc ?? DateTime.UtcNow;
			MatchId = matchId;
			Player1 = player1;
			QueueKey = queueKey;
			if (queueKey.MatchModus == MatchModus.Bot)
			{
				// a match lobby against a bot is instantly ready
				Status = TicketStatus.OpponentFound;
			}
			else
			{
				Status = TicketStatus.WaitingForOpponent;
			}
		}

		/// <summary>
		/// Gets the uniquely identifier of a given match and its lobby.
		/// </summary>
		public Guid MatchId { get; private set; }
		
		/// <summary>
		/// Gets the queue key determining the variant, type and modus of the given match.
		/// </summary>
		public QueueKey QueueKey { get; private set; }

		/// <summary>
		/// Gets the status of the given match lobby.
		/// </summary>
		public TicketStatus Status { get; private set; }

		/// <summary>
		/// Gets the web socket group name for this match lobby.
		/// </summary>
		public string GroupName => $"match_{MatchId}";

		/// <summary>
		/// Gets the first player to join the match lobby.
		/// </summary>
		public PlayerConnection Player1 { get; private set; }

		/// <summary>
		/// Gets the second player to join the match lobby, if any.
		/// </summary>
		public PlayerConnection? Player2 { get; private set; }

		/// <summary>
		/// Joins a second player to the match lobby.
		/// </summary>
		/// <param name="player2">Second player.</param>
		public void Join(PlayerConnection player2)
		{
			if (QueueKey.MatchModus == MatchModus.Bot)
			{
				throw new InvalidOperationException("Second player cannot join a bot game");
			}

			Player2 = player2;
			Status = TicketStatus.OpponentFound;
		}
	}
}
