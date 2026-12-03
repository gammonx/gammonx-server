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
	}

	// <inheritdoc />
	public class GameSessionFactory : IGameSessionFactory
	{
		private readonly IDiceServiceFactory _diceServiceFactory;

        internal GameSessionImpl Restore(Guid matchId, GameSessionState state)
        {
            var dice = _diceServiceFactory.Create(DiceServiceType.Crypto);
            var board = BoardServiceFactory.Create(state.Modus);
            return state.Modus switch
            {
                GameModus.Backgammon => new BackgammonGameSession(matchId, state, board, dice),
                GameModus.Plakoto => new PlakotoGameSession(matchId, state, board, dice),
                GameModus.Fevga or GameModus.Portes or GameModus.Tavla => new GameSessionImpl(matchId, state, board, dice),
                _ => throw new InvalidDataException("Unknown game rules.")
            };
        }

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
	}
}
