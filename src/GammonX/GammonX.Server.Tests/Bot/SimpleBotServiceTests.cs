using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Tests.Utils;

namespace GammonX.Server.Tests.Bot
{
    public class SimpleBotServiceTests
    {
        [Theory]
        [InlineData(MatchVariant.Backgammon, GameModus.Backgammon, 42)]
        [InlineData(MatchVariant.Tavli, GameModus.Portes, 34257)]
        [InlineData(MatchVariant.Tavla, GameModus.Tavla, 2024)]
        public async Task SimpleBotCanPlayRandomStandardBoards(MatchVariant variant, GameModus modus, int seed)
        {
            // Arrange: exercise the random-board fixture without requiring the external Mars service.
            var botService = new SimpleBotService();

            // Act and assert
            await BotAssertions.AssertCanPlayRandomStandardBoardAsync(variant, modus, seed, botService);
        }
    }
}
