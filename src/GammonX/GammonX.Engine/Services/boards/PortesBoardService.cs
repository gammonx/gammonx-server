using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    // <inheritdoc />
    internal class PortesBoardService : BoardBaseServiceImpl
    {
        // <inheritdoc />
        public override GameModus Modus => GameModus.Portes;

        // <inheritdoc />
        public override IBoardModel CreateBoard()
        {
            return new PortesBoardModelImpl();
        }

        // <inheritdoc />
        public override IBoardModel CreateBoard(BoardModelContract contract)
        {
            return new PortesBoardModelImpl(contract);
        }
    }
}