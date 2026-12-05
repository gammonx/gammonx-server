using GammonX.Models.Contracts;

using GammonX.Engine.Services;

using GammonX.Models.Enums;

using GammonX.Server.Models;
using GammonX.Server.Models.gameSession;

namespace GammonX.Server.Services
{
	/// <summary>
	/// Provides a factory to create game sessions based on the match id and game modus.
	/// </summary>
	public interface IGameSessionFactory
	{
		/// <summary>
		/// Create a new game session model based on the match id and game modus.
		/// </summary>
		/// <param name="matchId">Match id.</param>
		/// <param name="modus">Game modus.</param>
		/// <returns>A game session</returns>
		IGameSessionModel Create(Guid matchId, GameModus modus);

		/// <summary>
		/// Restores a game session from its persisted state.
		/// </summary>
		/// <param name="matchId">Match id.</param>
		/// <param name="state">The persisted game state.</param>
		/// <returns>The restored game session.</returns>
		/// <exception cref="InvalidDataException">Thrown if the state names unknown game rules.</exception>
		IGameSessionModel Restore(Guid matchId, GameSessionState state);
	}

	// <inheritdoc />
	public class GameSessionFactory : IGameSessionFactory
	{
		private readonly IDiceServiceFactory _diceServiceFactory;

		public GameSessionFactory(IDiceServiceFactory diceServiceFactory)
		{
			_diceServiceFactory = diceServiceFactory;
		}

		// <inheritdoc />
		public IGameSessionModel Create(Guid matchId, GameModus modus)
		{
			var diceService = _diceServiceFactory.Create(DiceServiceType.Crypto);
			var boardService = BoardServiceFactory.Create(modus);

			switch (modus)
			{
				case GameModus.Portes:
					return new GameSessionImpl(matchId, modus, boardService, diceService);
				case GameModus.Plakoto:
					return new PlakotoGameSession(matchId, modus, boardService, diceService);
				case GameModus.Fevga:
					return new GameSessionImpl(matchId, modus, boardService, diceService);
				case GameModus.Backgammon:
					return new BackgammonGameSession(matchId, modus, boardService, diceService);
				case GameModus.Tavla:
					return new GameSessionImpl(matchId, modus, boardService, diceService);
				default:
					throw new ArgumentOutOfRangeException(nameof(modus), modus, "Unknown game variant.");
			}
		}

		/// <inheritdoc />
		public IGameSessionModel Restore(Guid matchId, GameSessionState state)
		{
			var dice = _diceServiceFactory.Create(DiceServiceType.Crypto);
			var board = BoardServiceFactory.Create(state.Modus);
			return Restore(matchId, state, board, dice);
		}

		/// <summary>
		/// Restores a game session from its persisted state with the given board rules and dice.
		/// </summary>
		/// <param name="matchId">Match id.</param>
		/// <param name="state">The persisted game state.</param>
		/// <param name="board">The board rules of the game modus.</param>
		/// <param name="dice">The dice of the restored game.</param>
		/// <returns>The restored game session.</returns>
		/// <exception cref="InvalidDataException">Thrown if the state names unknown game rules.</exception>
		internal static IGameSessionModel Restore(Guid matchId, GameSessionState state, IBoardService board, IDiceService dice)
		{
			return state.Modus switch
			{
				GameModus.Backgammon => new BackgammonGameSession(matchId, state, board, dice),
				GameModus.Plakoto => new PlakotoGameSession(matchId, state, board, dice),
				GameModus.Fevga or GameModus.Portes or GameModus.Tavla => new GameSessionImpl(matchId, state, board, dice),
				_ => throw new InvalidDataException("Unknown game rules.")
			};
		}
	}
}
