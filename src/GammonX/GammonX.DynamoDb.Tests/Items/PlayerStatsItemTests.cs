using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items
{
    public class PlayerStatsItemTests
    {
        [Fact]
        public void LegacyStatsWithoutSourceWatermarkDeserializeAsNull()
        {
            var player = ItemFactory.CreatePlayer();
            var legacyStats = ItemFactory.CreatePlayerStats(player, MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame);
            var factory = ItemFactoryCreator.Create<PlayerStatsItem>();
            var attributes = factory.CreateItem(legacyStats);

            Assert.False(attributes.ContainsKey("SourceMatchEndedAt"));
            Assert.Null(factory.CreateItem(attributes).SourceMatchEndedAt);
        }

        [Fact]
        public void PlayerStatsItemDoesNotSupportGlobalSearchIndices()
        {
            var playerItemFactory = ItemFactoryCreator.Create<PlayerStatsItem>();
            Assert.NotNull(playerItemFactory);
            Assert.Equal("PLAYER#{0:D}", playerItemFactory.PKFormat);
            Assert.Equal("STATS#{0}#{1}#{2}", playerItemFactory.SKFormat);
            Assert.Equal("STATS#", playerItemFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKPrefix);
        }
    }
}
