using GammonX.Models.Contracts;
using GammonX.Models.Helpers;

using GammonX.Server.Bot;

namespace GammonX.Server.Models
{
    /// <summary>
    /// Represents a players connection in a signalR match lobby hub.
    /// </summary>
    public sealed class PlayerConnection
	{
        internal PlayerConnection(Guid playerId, string? connectionId, DateTime lastSeenUtc)
        {
            Id = playerId;
            ConnectionId = connectionId;
            LastSeenUtc = lastSeenUtc;
        }

		public PlayerConnection(Guid playerId)
		{
			Id = playerId;
			LastSeenUtc = DateTime.UtcNow;
        }

        public PlayerConnection(Guid playerId, string connectionId)
        {
            Id = playerId;
			ConnectionId = connectionId;
            LastSeenUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Gets the web socket connection id of the player in the lobby.
        /// </summary>
        public string? ConnectionId { get; private set; }

        /// <summary>
        /// Gets whether this connection uses the reserved bot connection ID.
        /// </summary>
        public bool IsBot => string.Equals(ConnectionId, WellKnownBotPlayers.ConnectionId, StringComparison.Ordinal);
		
		/// <summary>
		/// Gets the player id of the connection.
		/// </summary>
		public Guid Id { get; private set; }

        /// <summary>
        /// Gets or sets the date time when this player connection was last seen (utc).
        /// </summary>
        public DateTime LastSeenUtc
        {
            get;
            set => field = DateTimeHelper.RequireUtc(value, nameof(LastSeenUtc));
        }

        /// <summary>
        /// Gets or sets the time span left on how long the player can be disconnected before he resigns the match.
        /// </summary>
		public TimeSpan DisconnectGracePeriod { get; set; } = TurnDeadlineRules.DisconnectGrace;

        internal Guid? DeadlineConnectionGeneration { get; set; }

        /// <summary>
        /// Sets the web socket connection id for this player connection.
        /// </summary>
        /// <param name="connectionId">The web socket connection id.</param>
        public void SetConnectionId(string? connectionId) 
		{
			ConnectionId = connectionId;
		}
	}
}
