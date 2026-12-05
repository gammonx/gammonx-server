using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Stats;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items
{
    public class RatingPeriodItemTests
    {
        [Fact]
        public void RatingPeriodItemDoesNotSupportGlobalSearchIndices()
        {
            var ratingPeriodFactory = ItemFactoryCreator.Create<RatingPeriodItem>();
            Assert.NotNull(ratingPeriodFactory);
            Assert.Equal("PLAYER#{0:D}", ratingPeriodFactory.PKFormat);
            Assert.Equal("MATCH#{0}#{1}#{2}#{3:D}", ratingPeriodFactory.SKFormat);
            Assert.Equal("MATCH#", ratingPeriodFactory.SKPrefix);
            Assert.Throws<InvalidOperationException>(() => ratingPeriodFactory.GSI1PKFormat);
            Assert.Throws<InvalidOperationException>(() => ratingPeriodFactory.GSI1SKFormat);
            Assert.Throws<InvalidOperationException>(() => ratingPeriodFactory.GSI1SKPrefix);
        }
    }
}
