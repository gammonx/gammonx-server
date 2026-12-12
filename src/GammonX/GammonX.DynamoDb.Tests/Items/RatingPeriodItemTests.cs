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

        [Theory]
        [InlineData(1250.5, 61.25)]
        [InlineData(null, null)]
        public void PostMatchRatingSurvivesTheRoundTrip(double? postMatchRating, double? postMatchRatingDeviation)
        {
            // Arrange
            var factory = ItemFactoryCreator.Create<RatingPeriodItem>();
            var period = ItemFactory.CrateRatingPeriod(ItemFactory.CreatePlayer(), ItemFactory.CreatePlayer(),
                ItemFactory.CreateMatch(Guid.NewGuid(), ItemFactory.CreatePlayer(), MatchResult.Won, MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame));
            period.PostMatchRating = postMatchRating;
            period.PostMatchRatingDeviation = postMatchRatingDeviation;

            // Act
            var attributes = factory.CreateItem(period);
            var restored = factory.CreateItem(attributes);

            // Assert
            Assert.Equal(postMatchRating.HasValue, attributes["PostMatchRating"].NULL != true);
            Assert.Equal(postMatchRating, restored.PostMatchRating);
            Assert.Equal(postMatchRatingDeviation, restored.PostMatchRatingDeviation);
        }

        [Fact]
        public void PeriodsWithoutPostMatchRatingAttributesAreRead()
        {
            // Arrange
            var factory = ItemFactoryCreator.Create<RatingPeriodItem>();
            var period = ItemFactory.CrateRatingPeriod(ItemFactory.CreatePlayer(), ItemFactory.CreatePlayer(),
                ItemFactory.CreateMatch(Guid.NewGuid(), ItemFactory.CreatePlayer(), MatchResult.Won, MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame));
            var attributes = factory.CreateItem(period);
            attributes.Remove("PostMatchRating");
            attributes.Remove("PostMatchRatingDeviation");

            // Act
            var restored = factory.CreateItem(attributes);

            // Assert
            Assert.Null(restored.PostMatchRating);
            Assert.Null(restored.PostMatchRatingDeviation);
        }
    }
}
