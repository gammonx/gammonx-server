using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Lambda.Handlers;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

using Moq;

using Xunit;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Lambda.Tests.Gateway;

public class GetMatchHistoryHandlerTests
{
    private const string MatText = ";[Match '47550209-963e-45f4-a3a4-c54ad163559c']\nWhite Roll 3 5\n";

    [Fact]
    public async Task AStoredHistoryIsReturnedCompressed()
    {
        // Arrange
        var matchId = Guid.NewGuid();
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.ReadAsync<MatchHistoryItem>(matchId, "HISTORY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchHistoryItem { MatchId = matchId, Data = MatText, Format = HistoryFormat.MAT });
        repo.Setup(r => r.GetItemsAsync<MatchItem>(matchId)).ReturnsAsync([]);
        var handler = new GetMatchHistoryHandler(repo.Object);

        // Act
        var result = await handler.HandleAsync(CreateRequest(matchId), new TestLambdaContext());

        // Assert
        var response = Assert.IsType<MatchHistoryResponseContract>(result);
        Assert.True(response.Found);
        Assert.Equal(matchId, response.MatchId);
        Assert.Equal(HistoryFormat.MAT, response.Format);
        var text = new MATParser().DecodeBinary(Convert.FromBase64String(response.Data!));
        Assert.Equal(MatText, text);
        Assert.Empty(response.Players);
    }

    [Fact]
    public async Task ARankedMatchReturnsItsContextAndTheRatingChangeOfEachPlayer()
    {
        // Arrange
        var matchId = Guid.NewGuid();
        var rated = CreateMatchItem(matchId, Guid.NewGuid(), MatchModus.Ranked);
        var notYetRated = CreateMatchItem(matchId, Guid.NewGuid(), MatchModus.Ranked);
        var period = new RatingPeriodItem
        {
            PlayerId = rated.PlayerId,
            MatchId = matchId,
            Variant = rated.Variant,
            Type = rated.Type,
            Modus = rated.Modus,
            PlayerRating = 1500,
            PostMatchRating = 1512.5,
        };
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.ReadAsync<MatchHistoryItem>(matchId, "HISTORY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchHistoryItem { MatchId = matchId, Data = MatText, Format = HistoryFormat.MAT });
        repo.Setup(r => r.GetItemsAsync<MatchItem>(matchId)).ReturnsAsync([rated, notYetRated]);
        repo.Setup(r => r.ReadAsync<RatingPeriodItem>(rated.PlayerId, period.SK, It.IsAny<CancellationToken>())).ReturnsAsync(period);
        repo.Setup(r => r.ReadAsync<RatingPeriodItem>(notYetRated.PlayerId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RatingPeriodItem?)null);
        var handler = new GetMatchHistoryHandler(repo.Object);

        // Act
        var result = await handler.HandleAsync(CreateRequest(matchId), new TestLambdaContext());

        // Assert
        var response = Assert.IsType<MatchHistoryResponseContract>(result);
        Assert.Equal(MatchVariant.Backgammon, response.Variant);
        Assert.Equal(MatchModus.Ranked, response.Modus);
        Assert.Equal(MatchType.SevenPointGame, response.Type);
        Assert.Collection(response.Players,
            player => Assert.Equal((rated.PlayerId, (double?)12.5), (player.PlayerId, player.RatingChange)),
            player => Assert.Equal((notYetRated.PlayerId, (double?)null), (player.PlayerId, player.RatingChange)));
    }

    [Fact]
    public async Task AnUnrankedMatchReadsNoRatingPeriod()
    {
        // Arrange
        var matchId = Guid.NewGuid();
        var matchItem = CreateMatchItem(matchId, Guid.NewGuid(), MatchModus.Normal);
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.ReadAsync<MatchHistoryItem>(matchId, "HISTORY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchHistoryItem { MatchId = matchId, Data = MatText, Format = HistoryFormat.MAT });
        repo.Setup(r => r.GetItemsAsync<MatchItem>(matchId)).ReturnsAsync([matchItem]);
        var handler = new GetMatchHistoryHandler(repo.Object);

        // Act
        var result = await handler.HandleAsync(CreateRequest(matchId), new TestLambdaContext());

        // Assert
        var response = Assert.IsType<MatchHistoryResponseContract>(result);
        var player = Assert.Single(response.Players);
        Assert.Equal(matchItem.PlayerId, player.PlayerId);
        Assert.Null(player.RatingChange);
    }

    [Fact]
    public async Task AMissingHistoryIsReportedAsNotFoundWithItsPlayers()
    {
        // Arrange
        var matchId = Guid.NewGuid();
        var playerId = Guid.NewGuid();
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.ReadAsync<MatchHistoryItem>(matchId, "HISTORY", It.IsAny<CancellationToken>()))
            .ReturnsAsync((MatchHistoryItem?)null);
        repo.Setup(r => r.GetItemsAsync<MatchItem>(matchId)).ReturnsAsync([CreateMatchItem(matchId, playerId, MatchModus.Normal)]);
        var handler = new GetMatchHistoryHandler(repo.Object);

        // Act
        var result = await handler.HandleAsync(CreateRequest(matchId), new TestLambdaContext());

        // Assert
        var response = Assert.IsType<MatchHistoryResponseContract>(result);
        Assert.False(response.Found);
        Assert.Null(response.Data);
        Assert.Equal(playerId, Assert.Single(response.Players).PlayerId);
    }

    private static MatchItem CreateMatchItem(Guid matchId, Guid playerId, MatchModus modus)
    {
        return new MatchItem
        {
            Id = matchId,
            PlayerId = playerId,
            Variant = MatchVariant.Backgammon,
            Modus = modus,
            Type = MatchType.SevenPointGame,
        };
    }

    private static APIGatewayProxyRequest CreateRequest(Guid matchId)
    {
        return new APIGatewayProxyRequest
        {
            PathParameters = new Dictionary<string, string> { ["id"] = matchId.ToString() },
        };
    }
}
