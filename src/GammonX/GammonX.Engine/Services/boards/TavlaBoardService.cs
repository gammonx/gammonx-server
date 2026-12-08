using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    // <inheritdoc />
    internal class TavlaBoardService : BoardBaseServiceImpl
    {
        // <inheritdoc />
        public override GameModus Modus => GameModus.Tavla;

        // <inheritdoc />
        public override IBoardModel CreateBoard()
        {
            return new TavlaBoardModelImpl();
        }

        // <inheritdoc />
        public override IBoardModel CreateBoard(BoardModelContract contract)
        {
            return new TavlaBoardModelImpl(contract);
        }
    }
}