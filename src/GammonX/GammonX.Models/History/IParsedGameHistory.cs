using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

namespace GammonX.Models.History
{
	/// <summary>
	/// Marker interface for a parsed game history using a specific format.
	/// </summary>
	public interface IParsedGameHistory
	{
		/// <summary>
		/// Gets the format of this game history.
		/// </summary>
		HistoryFormat Format { get; }

		/// <summary>
		/// Gets the id of the game.
		/// </summary>
		Guid Id { get; }

		/// <summary>
		/// Gets the id of the player who plays the white checkers.
		/// </summary>
		Guid Player1Id { get; }

		/// <summary>
		/// Gets the id of the player who plays the black checkers.
		/// </summary>
		Guid Player2Id { get; }

		/// <summary>
		/// Gets the player id of the game winner.
		/// </summary>
		Guid Winner { get; }

		/// <summary>
		/// Gets the amount of points awarded to the winner.
		/// </summary>
		int Points { get; }

		/// <summary>
		/// Gets whether play ended while the final roll still had legal moves.
		/// </summary>
		bool InterruptedTurn { get; }

		/// <summary>
		/// Gets the date time when the game started.
		/// </summary>
		DateTime StartedAt { get; }

		/// <summary>
		/// Gets the date time when the game has ended.
		/// </summary>
		DateTime EndedAt { get; }

		/// <summary>
		/// Gets or sets a list of game session events.
		/// </summary>
        List<IMatEvent> Events { get; set; }

        /// <summary>
        /// Gets the modus of the played game.
        /// </summary>
        GameModus Modus { get; }

		/// <summary>
		/// Calculates the amount of double dices for the given player.
		/// </summary>
		/// <param name="playerId">Player id.</param>
		/// <returns>Returns amount of double dices</returns>
		int DoubleDiceCount(Guid playerId);

        /// <summary>
        /// Calculates the amount of double offers for the given player.
        /// </summary>
        /// <param name="playerId">Player id.</param>
        /// <returns>Returns the amount of double offers.</returns>
        int DoubleOfferCount(Guid playerId);

        /// <summary>
        /// Calculates the amount of turns for the given player.
        /// </summary>
        /// <param name="playerId">Player id.</param>
        /// <returns>Returns the turn count.</returns>
        int TurnCount(Guid playerId);

		/// <summary>
		/// Calculates the game duration.
		/// </summary>
		/// <returns>Returns the game duration.</returns>
		TimeSpan Duration();
	}
}
