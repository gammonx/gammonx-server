using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

namespace GammonX.DynamoDb.Tests.Items
{
    public class MatchHistoryItemTests
    {
        [Fact]
        public void MatchHistoryItemDoesSupportGlobalSearchIndices()
        {
            var matchHistoryItemFactory = ItemFactoryCreator.Create<MatchHistoryItem>();
            Assert.NotNull(matchHistoryItemFactory);
            Assert.Equal("MATCH#{0:D}", matchHistoryItemFactory.PKFormat);
            Assert.Equal("HISTORY", matchHistoryItemFactory.SKFormat);
            Assert.Equal("HISTORY", matchHistoryItemFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => matchHistoryItemFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => matchHistoryItemFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => matchHistoryItemFactory.GSI1SKPrefix);
        }

        [Fact]
        public void MatchHistoryFactoryStoresDataAsBinary()
        {
            var historyItem = ItemFactory.CreateMatchHistory(Guid.NewGuid());
            historyItem.Data = ";[Match 'history']\r\n;[Length '1']\n";
            var factory = ItemFactoryCreator.Create<MatchHistoryItem>();

            var attributes = factory.CreateItem(historyItem);

            Assert.NotNull(attributes["Data"].B);
            Assert.NotEqual(0, attributes["Data"].B.Length);
            Assert.Null(attributes["Data"].S);
            Assert.Equal(nameof(HistoryFormat.MAT), attributes["Format"].S);
            Assert.Equal(historyItem.Data, factory.CreateItem(attributes).Data);
        }
    }
}
