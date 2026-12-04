using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items
{
    public class MatchItemTests
    {
        [Fact]
        public void MatchItemDoesSupportGlobalSearchIndices()
        {
            var matchItemFactory = ItemFactoryCreator.Create<MatchItem>();
            Assert.NotNull(matchItemFactory);
            Assert.Equal("MATCH#{0:D}", matchItemFactory.PKFormat);
            Assert.Equal("DETAILS#{0}", matchItemFactory.SKFormat);
            Assert.Equal("DETAILS#", matchItemFactory.SKPrefix);
            Assert.Equal("PLAYER#{0:D}", matchItemFactory.GSI1PKFormat);
            Assert.Equal("MATCH#{0}#{1}#{2}#{3}", matchItemFactory.GSI1SKFormat);
            Assert.Equal("MATCH#", matchItemFactory.GSI1SKPrefix);
            Assert.Equal("MATCH#{0}#{1}#{2}", ((MatchItemFactory)matchItemFactory).GSI1SKAllFormat);
        }
    }
}
