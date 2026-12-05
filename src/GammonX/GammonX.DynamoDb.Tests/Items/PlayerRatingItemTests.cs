using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Services;
using GammonX.DynamoDb.Stats;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items
{
    public class PlayerRatingItemTests
    {
        [Fact]
        public void PlayerRatingsItemDoesNotSupportGlobalSearchIndices()
        {
            var playerItemFactory = ItemFactoryCreator.Create<PlayerRatingItem>();
            Assert.NotNull(playerItemFactory);
            Assert.Equal("PLAYER#{0:D}", playerItemFactory.PKFormat);
            Assert.Equal("RATING#{0}#{1}", playerItemFactory.SKFormat);
            Assert.Equal("RATING#", playerItemFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKPrefix);
        }

        [Fact]
        public void LegacyPlayerRatingWithoutRevisionUsesRevisionZero()
        {
            var player = ItemFactory.CreatePlayer();
            var rating = ItemFactory.CreatePlayerRating(player, MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame);
            var factory = ItemFactoryCreator.Create<PlayerRatingItem>();
            var attributes = factory.CreateItem(rating);
            attributes.Remove("Revision");

            var restored = factory.CreateItem(attributes);

            Assert.Equal(0, restored.Revision);
        }
    }
}
