using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Newtonsoft.Json;

using System.Net;
using System.Net.Http.Json;

namespace GammonX.Mars.Server.Tests.Controllers;

public class AnalysisControllerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string GameRoute = "api/analysis/game";
    private const string MatchRoute = "api/analysis/match";
    private const string MatchHeader = """
        ;[Match '47550209-963e-45f4-a3a4-c54ad163559c']
        ;[Name 'Backgammon Normal SevenPointGame']
        ;[Player 1 White Checkers '7b717dc4-11d3-4a9e-b102-d62f23f03af8']
        ;[Player 2 Black Checkers '9d0bde9e-6d4b-43d9-8889-60ec55095d09']
        ;[Length '2']
        """;

    // the opening turns of a recorded game; the analysis does not need a finished game
    private const string OpeningHistory = """
        ;[Game 'e65aee5c-80ed-4494-99e7-340991d100be']
        ;[Player 1 White Checkers '7b717dc4-11d3-4a9e-b102-d62f23f03af8']
        ;[Player 2 Black Checkers '9d0bde9e-6d4b-43d9-8889-60ec55095d09']
        ;[Game Modus 'Backgammon']
        ;[Winner '7b717dc4-11d3-4a9e-b102-d62f23f03af8']
        ;[Points '1']
        White Roll 3 5
        White Move 18/21
        White Move 16/21
        Black Roll 5 6
        Black Move 23/17
        Black Move 17/12
        White Roll 2 4
        White Move 16/20
        White Move 18/20
        Black Roll 2 4
        Black Move 7/3
        Black Move 5/3
        """;

    private readonly WebApplicationFactory<Program> _factory;

    public AnalysisControllerTests(WebApplicationFactory<Program> factory)
    {
        // one ply keeps the analysis of the real nets fast; post-configuring wins over the ANALYSIS__* variables
        // that the .env files load into the process
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.PostConfigure<AnalysisServiceOptions>(options => options.SEARCH_DEPTH = SearchDepth.OnePly)));
    }

    [Fact]
    public async Task TheVersionNamesEveryGameModusWithItsNetAndDepth()
    {
        // Arrange
        using var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("api/analysis/version", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var payload = JsonConvert.DeserializeObject<ResponseContract<AnalysisVersionPayload>>(json)!.Payload;
        var versions = payload.Version.Split(';');
        Assert.Equal(["Backgammon", "Tavla", "Portes", "Plakoto", "Fevga"], versions.Select(version => version.Split(':')[0]));
        Assert.All(versions, version => Assert.Contains("/1ply/", version));
        Assert.All(versions, version => Assert.EndsWith("/v4", version));
    }

    [Fact]
    public async Task AGameIsAnalysedFromItsCompressedHistory()
    {
        // Arrange
        using var client = _factory.CreateClient();
        var request = CreateRequest(OpeningHistory, matchLength: 7);

        // Act
        var response = await client.PostAsJsonAsync(GameRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var payload = JsonConvert.DeserializeObject<ResponseContract<GameAnalysisPayload>>(json)!.Payload;

        Assert.Equal(Guid.Parse("e65aee5c-80ed-4494-99e7-340991d100be"), payload.GameId);
        Assert.Equal(GameModus.Backgammon, payload.Modus);
        Assert.StartsWith("Backgammon:", payload.Version);
        Assert.Contains("/1ply/", payload.Version);
        Assert.Equal(4, payload.Decisions.Count(decision => decision.Kind == DecisionKind.Checker));
        Assert.All(payload.Decisions.Where(decision => decision.Kind == DecisionKind.Checker), decision => Assert.NotNull(decision.Luck));
        Assert.Equal(Guid.Parse("7b717dc4-11d3-4a9e-b102-d62f23f03af8"), payload.White.PlayerId);
        Assert.Equal(payload.White.Luck, payload.Black.OpponentLuck, 10);
        Assert.NotNull(payload.White.MwcLoss);
        Assert.Equal(1, payload.White.Points);
        Assert.Equal(0, payload.Black.Points);
        foreach (var decision in payload.Decisions)
        {
            var replayable = decision.Kind == DecisionKind.Checker && decision.Counted
                && decision.Class is DecisionClass.Error or DecisionClass.Blunder;
            Assert.Equal(replayable, decision.BoardBefore != null);
        }
    }

    [Theory]
    [InlineData(11, 14, 0, 1)]
    [InlineData(0, 1, 11, 14)]
    public async Task ACheckerMistakeIncludesTheStartingBoardAndTheRecordedMoveOrder(int from1, int to1, int from2, int to2)
    {
        // Arrange: both sequences reach the same position, so the evaluator ranks only one of them.
        using var client = _factory.CreateClient();
        var header = OpeningHistory[..OpeningHistory.IndexOf("White Roll", StringComparison.Ordinal)];
        var history = header + $"""
            White Roll 3 1
            White Move {from1}/{to1}
            White Move {from2}/{to2}
            """;
        var request = CreateRequest(history, matchLength: 7);

        // Act
        using var response = await client.PostAsJsonAsync(GameRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var game = JsonConvert.DeserializeObject<ResponseContract<GameAnalysisPayload>>(json)!.Payload;
        var checker = Assert.Single(game.Decisions, decision => decision.Kind == DecisionKind.Checker);
        Assert.True(checker.Class is DecisionClass.Error or DecisionClass.Blunder);
        Assert.NotNull(checker.BoardBefore);
        var fields = checker.BoardBefore.Fields;
        Assert.Equal((-2, 0, -5, 0), (fields[0], fields[1], fields[11], fields[14]));
        var played = Assert.Single(checker.Candidates!, candidate => candidate.Played);
        Assert.Equal([(from1, to1), (from2, to2)], played.Moves.Select(move => (move.From, move.To)));
        Assert.Equal(checker.Loss, played.Loss);
        Assert.All(checker.Candidates!, candidate =>
        {
            Assert.NotNull(candidate.GameWinProbability);
            Assert.InRange(candidate.GameWinProbability.Value, 0d, 1d);
        });
        Assert.Contains(checker.Candidates!, candidate => !candidate.Played && candidate.Loss < played.Loss);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public async Task AnUndecodableHistoryIsRejected(string history)
    {
        // Arrange
        using var client = _factory.CreateClient();
        var request = new AnalyzeGameRequestContract { History = history, Format = HistoryFormat.MAT };

        // Act
        var response = await client.PostAsJsonAsync(GameRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnIllegalHistoryIsRejected()
    {
        // Arrange
        using var client = _factory.CreateClient();
        var illegal = OpeningHistory.Replace("White Move 16/21", "White Move 16/23");
        var request = CreateRequest(illegal, matchLength: null);

        // Act
        var response = await client.PostAsJsonAsync(GameRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ARequestWithoutAFreeSlotIsAnsweredWithServiceUnavailable()
    {
        // Arrange
        await using var busyFactory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.PostConfigure<AnalysisServiceOptions>(options =>
            {
                options.MAX_CONCURRENT_GAMES = 1;
                options.QUEUE_TIMEOUT_SECONDS = 0;
            })));
        using var client = busyFactory.CreateClient();
        var limiter = busyFactory.Services.GetRequiredService<AnalysisLimiter>();
        using var occupiedSlot = await limiter.TryEnterAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(occupiedSlot);
        var request = CreateRequest(OpeningHistory, matchLength: null);

        // Act
        var response = await client.PostAsJsonAsync(GameRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task AMatchIsAnalysedGameByGameWithCombinedSummaries()
    {
        // Arrange
        using var client = _factory.CreateClient();
        var secondGame = OpeningHistory.Replace("e65aee5c-80ed-4494-99e7-340991d100be", "f75aee5c-80ed-4494-99e7-340991d100be");
        var match = string.Join(Environment.NewLine, MatchHeader, OpeningHistory, secondGame);
        var request = new AnalyzeMatchRequestContract
        {
            History = Convert.ToBase64String(new MATParser().EncodeBinary(match)),
            Format = HistoryFormat.MAT,
            MatchLength = 7,
        };

        // Act
        var response = await client.PostAsJsonAsync(MatchRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var payload = JsonConvert.DeserializeObject<ResponseContract<MatchAnalysisPayload>>(json)!.Payload;

        Assert.Equal(Guid.Parse("47550209-963e-45f4-a3a4-c54ad163559c"), payload.MatchId);
        Assert.Equal(2, payload.Games.Length);
        Assert.Equal(payload.Games.Sum(game => game.White.Checker.Total), payload.White.Checker.Total);
        Assert.Equal(payload.Games.Sum(game => game.Black.CheckerEquityLoss), payload.Black.CheckerEquityLoss, 10);
        Assert.Equal(payload.Games.Sum(game => game.White.Luck), payload.White.Luck, 10);
    }

    [Fact]
    public async Task ASelectedGameIsAnalysedWithoutReplayingEarlierGames()
    {
        // Arrange
        using var client = _factory.CreateClient();
        var secondGameId = Guid.NewGuid();
        var secondGame = OpeningHistory.Replace("e65aee5c-80ed-4494-99e7-340991d100be", secondGameId.ToString());
        var firstGame = OpeningHistory.Replace("White Move 16/21", "White Move 16/23");
        var history = string.Join('\n', MatchHeader, firstGame, secondGame);
        var parser = new MATParser();
        var request = new AnalyzeMatchRequestContract
        {
            History = Convert.ToBase64String(parser.EncodeBinary(history)),
            MatchLength = 7,
            GameIds = [secondGameId],
        };

        // Act
        using var response = await client.PostAsJsonAsync(MatchRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var payload = JsonConvert.DeserializeObject<ResponseContract<MatchAnalysisPayload>>(json)!.Payload;
        var game = Assert.Single(payload.Games);
        Assert.Equal(secondGameId, game.GameId);
        Assert.Equal(game.White.Checker.Total, payload.White.Checker.Total);
    }

    [Fact]
    public async Task AMatchHistoryWithoutGamesIsRejected()
    {
        // Arrange
        using var client = _factory.CreateClient();
        var request = new AnalyzeMatchRequestContract
        {
            History = Convert.ToBase64String(new MATParser().EncodeBinary(MatchHeader)),
            Format = HistoryFormat.MAT,
            MatchLength = 7,
        };

        // Act
        var response = await client.PostAsJsonAsync(MatchRoute, request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static AnalyzeGameRequestContract CreateRequest(string history, int? matchLength)
    {
        var compressed = new MATParser().EncodeBinary(history);
        return new AnalyzeGameRequestContract
        {
            History = Convert.ToBase64String(compressed),
            Format = HistoryFormat.MAT,
            MatchLength = matchLength,
            WhitePoints = 0,
            BlackPoints = 0,
        };
    }
}
