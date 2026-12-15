using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Lambda.Handlers;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Moq;

using Xunit;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Lambda.Tests.Gateway;

public class GetPlayerMatchesHandlerTests
{
    private static readonly Guid PlayerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MatchesArePagedNewestFirst()
    {
        // Arrange
        // five matches ended one hour apart, stored in no particular order
        var matches = Enumerable.Range(0, 5).Select(hour => CreateMatch(Start.AddHours(hour))).Reverse().ToArray();
        var shuffled = new[] { matches[2], matches[0], matches[4], matches[1], matches[3] };
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.GetItemsByGSIPKAsync<MatchItem>(PlayerId)).ReturnsAsync(shuffled);
        var handler = new GetPlayerMatchesHandler(repo.Object);

        // Act
        var first = await ReadPageAsync(handler, limit: 2, cursor: null);
        var second = await ReadPageAsync(handler, limit: 2, cursor: first.NextCursor);
        var third = await ReadPageAsync(handler, limit: 2, cursor: second.NextCursor);

        // Assert
        var pagedIds = first.Matches.Concat(second.Matches).Concat(third.Matches).Select(match => match.Id);
        Assert.Equal(matches.Select(match => match.Id), pagedIds);
        Assert.NotNull(first.NextCursor);
        Assert.NotNull(second.NextCursor);
        Assert.Null(third.NextCursor);
        Assert.Single(third.Matches);
    }

    [Fact]
    public async Task MatchesEndingAtTheSameTimeAreOrderedByIdAcrossPages()
    {
        // Arrange
        var matches = Enumerable.Range(0, 3).Select(_ => CreateMatch(Start)).ToArray();
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.GetItemsByGSIPKAsync<MatchItem>(PlayerId)).ReturnsAsync(matches);
        var handler = new GetPlayerMatchesHandler(repo.Object);

        // Act
        var first = await ReadPageAsync(handler, limit: 1, cursor: null);
        var second = await ReadPageAsync(handler, limit: 1, cursor: first.NextCursor);
        var third = await ReadPageAsync(handler, limit: 1, cursor: second.NextCursor);

        // Assert
        var pagedIds = first.Matches.Concat(second.Matches).Concat(third.Matches).Select(match => match.Id).ToList();
        Assert.Equal(3, pagedIds.Distinct().Count());
        Assert.Null(third.NextCursor);
    }

    [Theory]
    [InlineData(5, null)]
    [InlineData(5, 0)]
    [InlineData(2, 7)]
    [InlineData(7, 2)]
    public async Task AMatchSummaryUsesTheOpponentPointsFromThePlayersRecord(int points, int? opponentPoints)
    {
        // Arrange
        var match = CreateMatch(Start);
        match.OpponentPoints = opponentPoints;
        match.Points = points;
        var repo = new Mock<IDynamoDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.GetItemsByGSIPKAsync<MatchItem>(PlayerId)).ReturnsAsync([match]);
        var handler = new GetPlayerMatchesHandler(repo.Object);

        // Act
        var page = await ReadPageAsync(handler, limit: 1, cursor: null);

        // Assert
        var summary = Assert.Single(page.Matches);
        Assert.Equal(points, summary.Points);
        Assert.Equal(opponentPoints, summary.OpponentPoints);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("101", null)]
    [InlineData("10", "not-a-cursor")]
    public async Task InvalidLimitsAndCursorsAreRejected(string limit, string? cursor)
    {
        // Arrange
        var repo = new Mock<IDynamoDbRepository>();
        var handler = new GetPlayerMatchesHandler(repo.Object);
        var request = CreateRequest(limit, cursor);

        // Act
        var read = () => handler.HandleAsync(request, new TestLambdaContext());

        // Assert
        await Assert.ThrowsAsync<FormatException>(read);
    }

    private static async Task<PlayerMatchesResponseContract> ReadPageAsync(GetPlayerMatchesHandler handler, int limit, string? cursor)
    {
        var request = CreateRequest(limit.ToString(), cursor);
        var result = await handler.HandleAsync(request, new TestLambdaContext());
        return Assert.IsType<PlayerMatchesResponseContract>(result);
    }

    private static APIGatewayProxyRequest CreateRequest(string limit, string? cursor)
    {
        var query = new Dictionary<string, string> { ["limit"] = limit };
        if (cursor != null)
        {
            query["cursor"] = cursor;
        }

        return new APIGatewayProxyRequest
        {
            PathParameters = new Dictionary<string, string> { ["id"] = PlayerId.ToString() },
            QueryStringParameters = query,
        };
    }

    private static MatchItem CreateMatch(DateTime endedAt)
    {
        return new MatchItem
        {
            Id = Guid.NewGuid(),
            PlayerId = PlayerId,
            Variant = MatchVariant.Backgammon,
            Modus = MatchModus.Ranked,
            Type = MatchType.SevenPointGame,
            Result = MatchResult.Won,
            OpponentPoints = 3,
            StartedAt = endedAt.AddMinutes(-30),
            EndedAt = endedAt,
        };
    }
}
