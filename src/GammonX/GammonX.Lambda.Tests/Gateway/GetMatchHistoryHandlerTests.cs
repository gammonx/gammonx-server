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
    }

    [Fact]
    public async Task AMissingHistoryIsReportedAsNotFound()
    {
        // Arrange
        var matchId = Guid.NewGuid();
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.ReadAsync<MatchHistoryItem>(matchId, "HISTORY", It.IsAny<CancellationToken>()))
            .ReturnsAsync((MatchHistoryItem?)null);
        var handler = new GetMatchHistoryHandler(repo.Object);

        // Act
        var result = await handler.HandleAsync(CreateRequest(matchId), new TestLambdaContext());

        // Assert
        var response = Assert.IsType<MatchHistoryResponseContract>(result);
        Assert.False(response.Found);
        Assert.Null(response.Data);
    }

    private static APIGatewayProxyRequest CreateRequest(Guid matchId)
    {
        return new APIGatewayProxyRequest
        {
            PathParameters = new Dictionary<string, string> { ["id"] = matchId.ToString() },
        };
    }
}
