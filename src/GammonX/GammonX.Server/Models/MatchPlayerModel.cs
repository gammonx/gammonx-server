using GammonX.Models.Contracts;
using GammonX.Server.Contracts;

namespace GammonX.Server.Models
{
	public class MatchPlayerModel : ICloneable
	{
		private PlayerConnection _playerConnection;

        internal void BindConnection(Services.IPlayerConnectionRepository connections)
        {
            if (Claimed && !IsBot && connections.Get(Id) is { } live)
            {
                _playerConnection = live;
            }
        }

        internal SeatState Capture()
        {
            return new(IsBot, NextGameAccepted, LastSeenUtc);
        }

        internal static MatchPlayerModel Restore(PlayerContract player, SeatState seat)
        {
            var connection = new PlayerConnection(player.Id, seat.IsBot ? Bot.WellKnownBotPlayers.ConnectionId : null, seat.LastSeenUtc);
            return new(connection)
            {
                Points = player.Points.GetValueOrDefault(),
                StartDiceRoll = player.StartDiceRoll,
                NextGameAccepted = seat.NextGameAccepted
            };
        }

		public MatchPlayerModel(PlayerConnection playerConnection)
		{
            _playerConnection = playerConnection;
		}

		/// <summary>
		/// Gets the web socket connection id of the player.
		/// </summary>
		public string ConnectionId => _playerConnection.ConnectionId!;

		/// <summary>
		/// Gets the player id.
		/// </summary>
		public Guid Id => _playerConnection.Id;

        /// <summary>
        /// Gets or sets the date time when this player connection was last seen (utc).
        /// </summary>
        public DateTime LastSeenUtc => _playerConnection.LastSeenUtc;

        /// <summary>
        /// Gets the starting dice roll value of the player.
        /// </summary>
        public int? StartDiceRoll { get; private set; } = null;

        /// <summary>
        /// Gets a boolean indicating if the given player already accepted the next game.
        /// </summary>
        public bool NextGameAccepted { get; private set; } = false;

		/// <summary>
		/// Gets the score of the player in the current match session.
		/// </summary>
		public int Points { get; internal set; } = 0;

		/// <summary>
		/// Gets a boolean indicating if the given player is a bot.
		/// </summary>
		/// <remarks>
		/// A player is identified as a bot by the reserved bot connection ID.
		/// </remarks>
		public bool IsBot => _playerConnection.IsBot;

		/// <summary>
		/// Gets a boolean indicating if the given player is claimed by a client.
		/// </summary>
		public bool Claimed => Id != Guid.Empty;

		/// <summary>
		/// Accepts the next game for this player.
		/// </summary>
		public void AcceptNextGame()
		{
			NextGameAccepted = true;
		}

		/// <summary>
		/// Resets the next game accepted state of this player.
		/// </summary>
		public void ActiveGameOver()
		{
			NextGameAccepted = false;
		}

        /// <summary>
        /// Sets the starting dice roll value of the player.
        /// </summary>
        /// <param name="roll">Dice roll value.</param>
        public void SetStartDiceRoll(int? roll)
		{
			StartDiceRoll = roll;
        }
		// <inheritdoc />
		public object Clone()
		{
			// we keep the player connection shared between clones, as it represents the actual connection of the player
			return new MatchPlayerModel(_playerConnection)
			{
				StartDiceRoll = this.StartDiceRoll,
				NextGameAccepted = this.NextGameAccepted,
				Points = this.Points
			};
		}
    }
}
