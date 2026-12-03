using System.Runtime.Serialization;

using GammonX.Models.Enums;
using GammonX.Models.Contracts;

namespace GammonX.Models.Contracts;

/// <summary>
/// Shared game state used in player events and cached sessions.
/// </summary>
[DataContract]
public class GameStatePayload : EventPayloadBase
{
        [DataMember(Name = "modus")]
		public GameModus Modus { get; set; }

		[DataMember(Name = "matchId")]
		public Guid MatchId { get; set; }

		[DataMember(Name = "id")]
		public Guid Id { get; set; }

		[DataMember(Name = "phase")]
		public GamePhase Phase { get; set; }

		[DataMember(Name = "activeTurn")]
		public Guid ActiveTurn { get; set; }

		[DataMember(Name = "turnNumber")]
		public int TurnNumber { get; set; }

        /// <summary>
        /// Gets or sets the dice rolls of the current turn.
        /// </summary>
        [DataMember(Name = "diceRolls")]
		public DiceRollContract[] DiceRolls { get; set; } = [];

		[DataMember(Name = "boardState")]
		public BoardModelContract BoardState { get; set; } = new();

    /// <summary>
	/// Creates a state projection with the available commands.
	/// </summary>
    /// <param name="allowedCommands">Commands for the viewing player.</param>
    public GameStatePayload(params string[] allowedCommands) : base(allowedCommands)
    {
    }
}
