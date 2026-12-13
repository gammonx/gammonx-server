using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;
using GammonX.Lambda;
using GammonX.Lambda.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

using Microsoft.Extensions.DependencyInjection;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Integration.Tests.Lambda.Gateway
{
    public class GetMatchHistoryHandlerTests
    {
        private const string MatText = ";[Match '47550209-963e-45f4-a3a4-c54ad163559c']\nWhite Roll 3 5\n";

        private readonly IServiceProvider _services;
        private readonly IDynamoDbRepository _repo;

        public GetMatchHistoryHandlerTests()
        {
            _services = Startup.Configure();
            _ = Startup.ConfigureDynamoDbTableAsync(_services);
            _repo = _services.GetRequiredService<IDynamoDbRepository>();
        }

        [Fact]
        public async Task AStoredRankedMatchIsReturnedWithItsHistoryPlayersAndRatingChange()
        {
            // Arrange
            var matchId = Guid.NewGuid();
            var winner = CreateMatchItem(matchId, Guid.NewGuid(), MatchResult.Won);
            var loser = CreateMatchItem(matchId, Guid.NewGuid(), MatchResult.Lost);
            var history = new MatchHistoryItem { MatchId = matchId, Data = MatText, Format = HistoryFormat.MAT };
            var period = new RatingPeriodItem
            {
                PlayerId = winner.PlayerId,
                OpponentId = loser.PlayerId,
                MatchId = matchId,
                Variant = winner.Variant,
                Type = winner.Type,
                Modus = winner.Modus,
                PlayerRating = 1500,
                PostMatchRating = 1520,
            };
            await _repo.SaveAsync(winner);
            await _repo.SaveAsync(loser);
            await _repo.SaveAsync(history);
            await _repo.SaveAsync(period);
            var context = new TestLambdaContext { Logger = new TestLambdaLogger() };
            var request = new APIGatewayProxyRequest { HttpMethod = "GET", Path = $"/matches/{matchId}/history" };

            try
            {
                // Act
                var handler = LambdaFunctionFactory.CreateApiHandler(request, _services, context);
                var result = await handler!.HandleAsync(request, context);

                // Assert
                var response = Assert.IsType<MatchHistoryResponseContract>(result);
                Assert.True(response.Found);
                Assert.Equal(MatText, new MATParser().DecodeBinary(Convert.FromBase64String(response.Data!)));
                Assert.Equal((MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame), (response.Variant, response.Modus, response.Type));
                var ratingChanges = response.Players.ToDictionary(player => player.PlayerId, player => player.RatingChange);
                Assert.Equal(2, ratingChanges.Count);
                Assert.Equal(20, ratingChanges[winner.PlayerId]);
                Assert.Null(ratingChanges[loser.PlayerId]);
            }
            finally
            {
                await _repo.DeleteAsync<MatchItem>(matchId, winner.SK);
                await _repo.DeleteAsync<MatchItem>(matchId, loser.SK);
                await _repo.DeleteAsync<MatchHistoryItem>(matchId, history.SK);
                await _repo.DeleteAsync<RatingPeriodItem>(period.PlayerId, period.SK);
            }
        }

        private static MatchItem CreateMatchItem(Guid matchId, Guid playerId, MatchResult result)
        {
            return new MatchItem
            {
                Id = matchId,
                PlayerId = playerId,
                Variant = MatchVariant.Backgammon,
                Modus = MatchModus.Ranked,
                Type = MatchType.SevenPointGame,
                Result = result,
                StartedAt = DateTime.UtcNow.AddMinutes(-20),
                EndedAt = DateTime.UtcNow,
            };
        }
    }
}
