using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

namespace GammonX.DynamoDb.Tests.Items
{
    public class GameHistoryItemTests
    {
        [Fact]
        public void GameHistoryItemDoesSupportGlobalSearchIndices()
        {
            var gameHistoryItemFactory = ItemFactoryCreator.Create<GameHistoryItem>();
            Assert.NotNull(gameHistoryItemFactory);
            Assert.Equal("GAME#{0:D}", gameHistoryItemFactory.PKFormat);
            Assert.Equal("HISTORY", gameHistoryItemFactory.SKFormat);
            Assert.Equal("HISTORY", gameHistoryItemFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => gameHistoryItemFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => gameHistoryItemFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => gameHistoryItemFactory.GSI1SKPrefix);
        }

        [Fact]
        public void GameHistoryFactoryStoresDataAsBinary()
        {
            var historyItem = ItemFactory.CreateGameHistory(Guid.NewGuid());
            historyItem.Data = ";[Game 'history']\r\nWhite Roll 1 2\n";
            var factory = ItemFactoryCreator.Create<GameHistoryItem>();

            var attributes = factory.CreateItem(historyItem);

            Assert.NotNull(attributes["Data"].B);
            Assert.NotEqual(0, attributes["Data"].B.Length);
            Assert.Null(attributes["Data"].S);
            Assert.Equal(nameof(HistoryFormat.MAT), attributes["Format"].S);
            Assert.Equal(historyItem.Data, factory.CreateItem(attributes).Data);
        }
    }
}
