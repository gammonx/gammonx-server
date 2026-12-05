using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Models;
using GammonX.Server.Services;

using GammonX.Server.Tests.Utils;

using Moq;

namespace GammonX.Server.Tests.Stubs
{
	internal class TavliStartGameSessionFactoryStub : IGameSessionFactory
	{
		public IGameSessionModel Create(Guid matchId, GameModus modus)
		{
			var diceService = CreateDiceService();
			var boardService = BoardServiceFactory.Create(modus);

			if (modus == GameModus.Plakoto)
			{
				return new PlakotoGameSession(
				matchId,
				modus,
				boardService,
				diceService
			);
			}
			else
			{
				return new GameSessionImpl(
				matchId,
				modus,
				boardService,
				diceService
			);
			}
		}
		/// <inheritdoc />
		public IGameSessionModel Restore(Guid matchId, GameSessionState state)
		{
			// The distributed repository restores the game on every lease; keep the stubbed dice for it.
			var diceService = CreateDiceService();
			var boardService = BoardServiceFactory.Create(state.Modus);
			return GameSessionFactory.Restore(matchId, state, boardService, diceService);
		}

		private static IDiceService CreateDiceService()
		{
			// dice service only returns a roll of 2 and 3
			var mock = new Mock<IDiceService>();
			mock.Setup(x => x.Roll(2, 6)).Returns([2, 3]);
			return mock.Object;
		}
	}

	internal class TavliEndGameSessionFactoryStub : IGameSessionFactory
	{
		public IGameSessionModel Create(Guid matchId, GameModus modus)
		{
			var diceService = CreateDiceService();

			// create boards which only needs one move to finish the game
			Mock<IBoardService> boardServiceMock = BoardUtils.CreateBoardServiceMock(modus);

			if (modus == GameModus.Portes)
			{
				var portesBoard = new PortesBoardModelImpl();
				// leave one white checker remaining on the board
				portesBoard.BearOffChecker(true, 14);
				portesBoard.SetFields(new int[24]);
				portesBoard.Fields[23] = -1;
				boardServiceMock.Setup(x => x.CreateBoard()).Returns(portesBoard);

				return new GameSessionImpl(
					matchId,
					modus,
					boardServiceMock.Object,
					diceService
				);
			}
			else if (modus == GameModus.Plakoto)
			{
				var plakotoBoard = new PlakotoBoardModelImpl();
				// leave one white checker remaining on the board
				plakotoBoard.BearOffChecker(true, 14);
				plakotoBoard.SetFields(new int[24]);
				plakotoBoard.Fields[23] = -1;
				boardServiceMock.Setup(x => x.CreateBoard()).Returns(plakotoBoard);

				return new PlakotoGameSession(
					matchId,
					modus,
					boardServiceMock.Object,
					diceService
				);
			}
			else if (modus == GameModus.Fevga)
			{
				var fevgaBoard = new FevgaBoardModelImpl();
				// leave one white checker remaining on the board
				fevgaBoard.BearOffChecker(true, 14);
				fevgaBoard.SetFields(new int[24]);
				fevgaBoard.Fields[23] = -1;
				fevgaBoard.RemoveFromHomeBar(true, 14);
				fevgaBoard.RemoveFromHomeBar(false, 14);
				boardServiceMock.Setup(x => x.CreateBoard()).Returns(fevgaBoard);

				return new GameSessionImpl(
					matchId,
					modus,
					boardServiceMock.Object,
					diceService
				);
			}
			else
			{
				throw new InvalidOperationException();
			}
		}
		/// <inheritdoc />
		public IGameSessionModel Restore(Guid matchId, GameSessionState state)
		{
			// The stored board already holds the shortened positions; only the stubbed dice must be kept.
			var diceService = CreateDiceService();
			var boardService = BoardUtils.CreateBoardServiceMock(state.Modus).Object;
			return GameSessionFactory.Restore(matchId, state, boardService, diceService);
		}

		private static IDiceService CreateDiceService()
		{
			// dice service only returns a roll of 2 and 3
			var diceServiceMock = new Mock<IDiceService>();
			diceServiceMock.Setup(x => x.Roll(2, 6)).Returns([2, 3]);
			return diceServiceMock.Object;
		}
	}
}
