using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

namespace GammonX.DynamoDb.Tests.Items
{
    public class PlayerItemTests
    {
        [Fact]
        public void PlayerItemDoesNotSupportGlobalSearchIndices()
        {
            var playerItemFactory = ItemFactoryCreator.Create<PlayerItem>();
            Assert.NotNull(playerItemFactory);
            Assert.Equal("PLAYER#{0:D}", playerItemFactory.PKFormat);
            Assert.Equal("PROFILE", playerItemFactory.SKFormat);
            Assert.Equal("PROFILE", playerItemFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => playerItemFactory.GSI1SKPrefix);
        }
    }
}
