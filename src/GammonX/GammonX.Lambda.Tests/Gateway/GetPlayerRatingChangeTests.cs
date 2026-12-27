using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;
using GammonX.Lambda.Handlers;
using GammonX.Models.Contracts;

using Moq;

using Xunit;

namespace GammonX.Lambda.Tests.Gateway
{
    public class GetPlayerRatingChangeTests
    {
        [Theory]
        [InlineData(1250d, 50d)]
        [InlineData(1150d, -50d)]
        [InlineData(1200d, 0d)]
        public async Task RatingChangeIsTheChangeOfTheSelectedMatchOnly(double postMatchRating, double expectedChange)
        {
            // Arrange
            // later matches moved the current rating to 1300; the change still belongs to the selected match
            var period = new RatingPeriodItem { PlayerRating = 1200, PostMatchRating = postMatchRating };
            var (handler, request, repo) = CreateHandler(currentRating: 1300, period);

            // Act
            var result = await handler.HandleAsync(request, new TestLambdaContext());

            // Assert
            var response = Assert.IsType<PlayerRatingResponseContract>(result);
            Assert.Equal(1300, response.Rating);
            Assert.Equal(1200, response.PreviousRating);
            Assert.Equal(expectedChange, response.RatingChange);
            repo.VerifyAll();
        }

        [Fact]
        public async Task RatingChangeStaysEmptyUntilThePeriodIsCommitted()
        {
            // Arrange
            var (handler, request, repo) = CreateHandler(currentRating: 1200, period: null);

            // Act
            var result = await handler.HandleAsync(request, new TestLambdaContext());

            // Assert
            var response = Assert.IsType<PlayerRatingResponseContract>(result);
            Assert.Null(response.PreviousRating);
            Assert.Null(response.RatingChange);
            repo.VerifyAll();
        }

        [Fact]
        public async Task RatingChangeStaysEmptyForPeriodsWithoutPostMatchRating()
        {
            // Arrange
            var period = new RatingPeriodItem { PlayerRating = 1200, PostMatchRating = null };
            var (handler, request, repo) = CreateHandler(currentRating: 1250, period);

            // Act
            var result = await handler.HandleAsync(request, new TestLambdaContext());

            // Assert
            var response = Assert.IsType<PlayerRatingResponseContract>(result);
            Assert.Equal(1200, response.PreviousRating);
            Assert.Null(response.RatingChange);
            repo.VerifyAll();
        }

        private static (GetPlayerRatingHandler Handler, APIGatewayProxyRequest Request, Mock<IDynamoDbRepository> Repo) CreateHandler(
            double currentRating,
            RatingPeriodItem? period)
        {
            var playerId = Guid.NewGuid();
            var matchId = Guid.NewGuid();
            var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
            var periods = period == null ? Array.Empty<RatingPeriodItem>() : new[] { period };
            repo.Setup(r => r.GetItemsConsistentlyAsync<RatingPeriodItem>(playerId, $"MATCH#Backgammon#FivePointGame#Ranked#{matchId}"))
                .ReturnsAsync(periods);
            repo.Setup(r => r.GetItemsConsistentlyAsync<PlayerRatingItem>(playerId, "RATING#Backgammon#FivePointGame"))
                .ReturnsAsync(new[] { new PlayerRatingItem { Rating = currentRating } });

            var request = new APIGatewayProxyRequest
            {
                PathParameters = new Dictionary<string, string>
                {
                    ["id"] = playerId.ToString(),
                    ["variant"] = "Backgammon",
                    ["type"] = "FivePointGame"
                },
                QueryStringParameters = new Dictionary<string, string> { ["matchId"] = matchId.ToString() }
            };

            return (new GetPlayerRatingHandler(repo.Object), request, repo);
        }
    }
}
