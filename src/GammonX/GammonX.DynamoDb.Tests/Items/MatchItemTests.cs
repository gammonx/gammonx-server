using GammonX.DynamoDb.Items;

using Amazon.DynamoDBv2.Model;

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

        [Theory]
        [InlineData(null, false)]
        [InlineData(null, true)]
        [InlineData(0, false)]
        public void OpponentPointsRoundTripAsAnOptionalNumber(int? opponentPoints, bool storeNullAttribute)
        {
            // Arrange
            var factory = ItemFactoryCreator.Create<MatchItem>();
            var match = new MatchItem { OpponentPoints = opponentPoints };
            var attributes = factory.CreateItem(match);
            var wroteOpponentPoints = attributes.ContainsKey("OpponentPoints");
            if (storeNullAttribute)
            {
                attributes["OpponentPoints"] = new AttributeValue { NULL = true };
            }

            // Act
            var restored = factory.CreateItem(attributes);

            // Assert
            Assert.Equal(opponentPoints, restored.OpponentPoints);
            Assert.Equal(opponentPoints.HasValue, wroteOpponentPoints);
        }
    }
}
