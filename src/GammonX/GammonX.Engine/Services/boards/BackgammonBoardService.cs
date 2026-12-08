using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    // <inheritdoc />
    internal class BackgammonBoardService : BoardBaseServiceImpl
    {
        // <inheritdoc />
        public override GameModus Modus => GameModus.Backgammon;

        // <inheritdoc />
        public override IBoardModel CreateBoard()
        {
            return new BackgammonBoardModelImpl();
        }

        // <inheritdoc />
        public override IBoardModel CreateBoard(BoardModelContract contract)
        {
            return new BackgammonBoardModelImpl(contract);
        }
    }
}