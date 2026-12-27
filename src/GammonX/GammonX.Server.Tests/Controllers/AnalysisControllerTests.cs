using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;
using GammonX.Models;

using GammonX.Server.Analysis;
using GammonX.Server.Models;
using GammonX.Server.Repository;
using GammonX.Server.Services;
using GammonX.Server.Tests.Stubs;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Moq;

using Newtonsoft.Json;

using System.Net;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Controllers
{
    [Collection(MatchServerCollection.Name)]
    public class AnalysisControllerTests : IClassFixture<WebApplicationFactory<Program>>
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly Guid _matchId = Guid.NewGuid();
        private readonly Guid _white = Guid.NewGuid();
        private readonly Guid _black = Guid.NewGuid();
        private readonly Guid _firstGame = Guid.NewGuid();
        private readonly Guid _secondGame = Guid.NewGuid();
        private readonly LocalAnalysisCache _cache = new();

        public AnalysisControllerTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory;
        }

        [Fact]
        public async Task AStrangerIsForbiddenAndNothingIsAnalysed()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var response = await client.GetAsync(MatchRoute(Guid.NewGuid()), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, mars.AnalysisCount);
        }

        [Fact]
        public async Task AMatchWithoutHistoryIsNotFound()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            await using var factory = CreateFactory(mars, CreateHistory(found: false));
            using var client = factory.CreateClient();

            // Act
            using var response = await client.GetAsync(MatchRoute(_white), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("NO_HISTORY", (await ReadAsync<RequestErrorPayload>(response)).Code);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AGameCacheHitIsCombinedWithTheMissingGameAndTheMatchIsCached(bool staleWinner)
        {
            // Arrange
            var mars = new MarsAnalysisStub(holdAnalyses: true);
            var games = CreateMatchAnalysis().Games;
            var token = TestContext.Current.CancellationToken;
            await _cache.SetGameAsync(_matchId, _firstGame, mars.Version, games[0], token);
            var stale = staleWinner ? CreateGame(_secondGame, 1, 0) : games[1];
            await _cache.SetGameAsync(_matchId, _secondGame, staleWinner ? mars.Version : "previous-version", stale, token);
            var missing = MatchAnalysisPayload.FromGames(_matchId, [games[1]]);
            mars.EnqueueMatchAnalysis(missing);
            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var pending = await client.GetAsync(MatchRoute(_white), TestContext.Current.CancellationToken);
            using var stillPending = await client.GetAsync(MatchRoute(_black), TestContext.Current.CancellationToken);
            mars.Release();
            using var ready = await PollUntilReadyAsync(client, MatchRoute(_white));
            using var cached = await client.GetAsync(MatchRoute(_black), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(2), pending.Headers.RetryAfter?.Delta);
            Assert.Equal(HttpStatusCode.Accepted, stillPending.StatusCode);
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
            Assert.Equal(1, mars.AnalysisCount);
            var requestedGames = mars.LastMatchRequest?.GameIds;
            Assert.NotNull(requestedGames);
            Assert.Equal(_secondGame, Assert.Single(requestedGames));
            var recovered = await _cache.GetGameAsync(_matchId, _secondGame, mars.Version, token);
            Assert.Equal(1, recovered?.Black.Points);
            Assert.NotEmpty(recovered!.Decisions);

            var view = await ReadAsync<MatchAnalysisViewPayload>(ready);
            Assert.Equal((MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame), (view.Variant, view.Modus, view.Type));
            Assert.Equal(mars.Version, view.Version);
            Assert.Equal((_white, _black), (view.White.PlayerId, view.Black.PlayerId));
            Assert.Equal((8.5, -8.5), (view.WhiteRatingChange, view.BlackRatingChange));
            Assert.Equal((1, 7), (view.White.Points, view.Black.Points));
            Assert.Equal((0, 1), (view.Games[1].White.Points, view.Games[1].Black.Points));
            Assert.Equal(2, view.White.Checker.Error);
            Assert.Equal(0.10, view.White.CheckerEquityLoss, 10);
            Assert.Equal([_firstGame, _secondGame], view.Games.Select(game => game.GameId));
            Assert.All(view.Games, game => Assert.Empty(game.Decisions));

            using var detailed = await client.GetAsync(GameRoute(_firstGame, _white), token);
            var detailedGame = await ReadAsync<GameAnalysisPayload>(detailed);
            Assert.Contains(detailedGame.Decisions, decision => decision.Kind == DecisionKind.Checker && decision.BoardBefore != null);
        }

        [Fact]
        public async Task AMatchWithEveryGameCachedNeedsNoNewAnalysis()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            var token = TestContext.Current.CancellationToken;
            foreach (var game in CreateMatchAnalysis().Games)
            {
                await _cache.SetGameAsync(_matchId, game.GameId, mars.Version, game, token);
            }

            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var response = await PollUntilReadyAsync(client, MatchRoute(_white));

            // Assert
            var view = await ReadAsync<MatchAnalysisViewPayload>(response);
            Assert.Equal([_firstGame, _secondGame], view.Games.Select(game => game.GameId));
            Assert.Equal(2, view.White.Checker.Error);
            Assert.Equal(0, mars.AnalysisCount);
        }

        [Fact]
        public async Task AGameShowsTheCallersDecisionsAndTheOpponentsAggregatesOnly()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            await _cache.SetMatchAsync(_matchId, mars.Version, CreateMatchAnalysis(), TestContext.Current.CancellationToken);
            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var response = await client.GetAsync(GameRoute(_firstGame, _black), TestContext.Current.CancellationToken);
            using var whiteResponse = await client.GetAsync(GameRoute(_firstGame, _white), TestContext.Current.CancellationToken);
            using var unknownGame = await client.GetAsync(GameRoute(Guid.NewGuid(), _black), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var game = await ReadAsync<GameAnalysisPayload>(response);
            Assert.Equal(2, game.Decisions.Length);
            Assert.All(game.Decisions, decision => Assert.False(decision.IsWhite));
            Assert.DoesNotContain(game.Decisions, decision => decision.BoardBefore != null);
            var whiteGame = await ReadAsync<GameAnalysisPayload>(whiteResponse);
            var mistake = Assert.Single(whiteGame.Decisions, decision => decision.BoardBefore != null);
            Assert.True(mistake.IsWhite);
            Assert.Equal(0, mistake.TurnIndex);
            Assert.Equal(0.05, game.White.CheckerEquityLoss);
            Assert.Equal(HttpStatusCode.NotFound, unknownGame.StatusCode);
            Assert.Equal(0, mars.AnalysisCount);
        }

        [Theory]
        [InlineData(GameModus.Backgammon, 4, 5, 7)]
        [InlineData(GameModus.Plakoto, 4, 5, 7)]
        [InlineData(GameModus.Fevga, 7, 8, 10)]
        public async Task BlackReceivesTheLiveBoardAndAllMovesWithoutChangingCachedAnalysis(GameModus modus, int from, int bestTo, int playedTo)
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            var analysis = CreateMatchAnalysis();
            var game = analysis.Games[0];
            game.Modus = modus;
            var board = new BoardModelContract { Fields = new int[24] };
            board.Fields[19] = 2;
            if (modus == GameModus.Plakoto)
            {
                board.PinnedFields = new int[24];
                board.PinnedFields[19] = -1;
            }

            var decision = game.Decisions[1];
            decision.Counted = true;
            decision.Class = DecisionClass.Error;
            decision.BoardBefore = board;
            decision.Candidates =
            [
                new CandidateAnalysisContract { Moves = [new MoveContract { From = 19, To = modus == GameModus.Fevga ? 20 : 18 }], GameWinProbability = 0.6 },
                new CandidateAnalysisContract { Moves = [new MoveContract { From = 19, To = modus == GameModus.Fevga ? 22 : 16 }], Played = true, Loss = 0.1 },
            ];
            await _cache.SetMatchAsync(_matchId, mars.Version, analysis, TestContext.Current.CancellationToken);
            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var response = await client.GetAsync(GameRoute(_firstGame, _black), TestContext.Current.CancellationToken);
            var view = await ReadAsync<GameAnalysisPayload>(response);

            // Assert
            var replay = Assert.Single(view.Decisions, item => item.BoardBefore != null);
            Assert.False(replay.IsWhite);
            Assert.Equal(-2, replay.BoardBefore!.Fields[from]);
            if (modus == GameModus.Plakoto)
            {
                Assert.Equal(1, replay.BoardBefore.PinnedFields![from]);
            }

            var best = replay.Candidates![0];
            var played = replay.Candidates[1];
            Assert.Equal((from, bestTo), (best.Moves[0].From, best.Moves[0].To));
            Assert.Equal((from, playedTo), (played.Moves[0].From, played.Moves[0].To));
            Assert.Equal(0.6, best.GameWinProbability);
            Assert.True(played.Played);
            Assert.Equal(0.1, played.Loss);
            Assert.Equal(2, decision.BoardBefore.Fields[19]);
            Assert.Equal(19, decision.Candidates[0].Moves[0].From);
        }

        [Fact]
        public async Task APollRecoversAMissingLiveJobAndRetriesAfterFailure()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            mars.EnqueueError(HttpStatusCode.ServiceUnavailable, 7);
            mars.EnqueueGameAnalysis(CreateMatchAnalysis().Games[0]);
            var match = new Mock<IMatchSessionModel>();
            var whiteConnection = new PlayerConnection(_white);
            var blackConnection = new PlayerConnection(_black);
            var white = new MatchPlayerModel(whiteConnection);
            var black = new MatchPlayerModel(blackConnection);
            match.SetupGet(model => model.Id).Returns(_matchId);
            match.SetupGet(model => model.Player1).Returns(white);
            match.SetupGet(model => model.Player2).Returns(black);
            var game = new Mock<IGameSessionModel>();
            game.SetupGet(model => model.Id).Returns(_firstGame);
            var result = new GameResultModel(_white, GameResult.Single, GameResult.LostSingle, 1);
            game.SetupGet(model => model.Result).Returns(result);
            game.Setup(model => model.GetHistory(_white, _black)).Returns(Mock.Of<IGameHistory>());
            match.Setup(model => model.GetGameSessions()).Returns([game.Object]);
            var sessions = new Mock<IMatchSessionRepository>();
            sessions.Setup(repository => repository.GetAsync(_matchId, It.IsAny<CancellationToken>())).ReturnsAsync(match.Object);
            await using var factory = CreateFactory(mars, CreateHistory(found: false), sessions.Object);
            using var client = factory.CreateClient();
            var route = GameSummaryRoute(_white);

            // Act
            using var pending = await client.GetAsync(route, TestContext.Current.CancellationToken);
            using var failed = await PollWhilePendingAsync(client, route);
            using var retried = await client.GetAsync(route, TestContext.Current.CancellationToken);
            using var ready = await PollUntilReadyAsync(client, route);
            using var denied = await client.GetAsync(GameSummaryRoute(Guid.NewGuid()), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(7), failed.Headers.RetryAfter?.Delta);
            Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(2, mars.AnalysisCount);
            var summary = await ReadAsync<GameAnalysisPayload>(ready);
            Assert.Equal((_white, _black), (summary.White.PlayerId, summary.Black.PlayerId));
            Assert.Empty(summary.Decisions);
            var cached = await _cache.GetGameAsync(_matchId, _firstGame, mars.Version, TestContext.Current.CancellationToken);
            Assert.NotNull(cached);
            Assert.NotEmpty(cached.Decisions);
        }

        [Fact]
        public async Task ColdHostServesBothPlayersFromTheEventCacheAndRejectsStrangers()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var mars = new MarsAnalysisStub();
            var history = new MatchHistoryResponseContract { MatchId = _matchId };
            var summary = MatchAnalysisViews.ToMatchView(CreateMatchAnalysis(), mars.Version, history);
            await _cache.SetEventSummaryAsync(summary, token);
            await using var factory = CreateFactory(mars, history);
            using var client = factory.CreateClient();

            // Act
            var routes = new[] { _white, _black }.Select(player => $"{MatchSummaryRoute(player)}&waitForHistory=true");
            var responses = await Task.WhenAll(routes.Select(route => client.GetAsync(route, token)));
            using var stranger = await client.GetAsync($"{MatchSummaryRoute(Guid.NewGuid())}&waitForHistory=true", token);

            // Assert
            foreach (var response in responses)
            {
                using (response)
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    var view = await ReadAsync<MatchAnalysisViewPayload>(response);
                    Assert.Equal(_matchId, view.MatchId);
                    Assert.All(view.Games, game => Assert.Empty(game.Decisions));
                }
            }
            Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
            Assert.Equal(0, mars.AnalysisCount);
        }

        [Fact]
        public async Task PostMatchDetailsWaitForPlayersAndHistoryEvenWhenTheEventSummaryIsReady()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var mars = new MarsAnalysisStub();
            var history = CreateHistory(found: false);
            var players = history.Players;
            history.Players = [];
            var analysis = CreateMatchAnalysis();
            await _cache.SetEventSummaryAsync(MatchAnalysisViews.ToMatchView(analysis, mars.Version, history), token);
            mars.EnqueueMatchAnalysis(analysis);
            await using var factory = CreateFactory(mars, history);
            using var client = factory.CreateClient();
            var matchRoute = $"{MatchRoute(_white)}&waitForHistory=true";
            var gameRoute = $"{GameRoute(_firstGame, _black)}&waitForHistory=true";

            // Act
            using var matchPending = await client.GetAsync(matchRoute, token);
            using var gamePending = await client.GetAsync(gameRoute, token);
            history.Players = players;
            using var historyPending = await client.GetAsync(gameRoute, token);
            using var stranger = await client.GetAsync($"{GameRoute(_firstGame, Guid.NewGuid())}&waitForHistory=true", token);
            history.Data = EncodeHistory();
            history.Found = true;
            using var match = await PollUntilReadyAsync(client, matchRoute);
            using var game = await PollUntilReadyAsync(client, gameRoute);

            // Assert
            foreach (var response in new[] { matchPending, gamePending, historyPending })
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                Assert.Equal("ANALYSIS_PENDING", (await ReadAsync<RequestErrorPayload>(response)).Code);
                Assert.Equal(TimeSpan.FromSeconds(2), response.Headers.RetryAfter?.Delta);
            }

            Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
            Assert.Equal(8.5, (await ReadAsync<MatchAnalysisViewPayload>(match)).WhiteRatingChange);
            var details = await ReadAsync<GameAnalysisPayload>(game);
            Assert.NotEmpty(details.Decisions);
            Assert.All(details.Decisions, decision => Assert.False(decision.IsWhite));
        }

        [Fact]
        public async Task EventLinksCanWaitForPublicationAndThenUseTheStoredAnalysis()
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            mars.EnqueueMatchAnalysis(CreateMatchAnalysis());
            var history = new MatchHistoryResponseContract { MatchId = _matchId };
            await using var factory = CreateFactory(mars, history);
            using var client = factory.CreateClient();
            var matchRoute = $"{MatchSummaryRoute(_white)}&waitForHistory=true";
            var gameRoute = $"{GameSummaryRoute(_black)}&waitForHistory=true";

            // Act
            using var waitingForMatch = await client.GetAsync(matchRoute, TestContext.Current.CancellationToken);
            using var waitingForGame = await client.GetAsync(gameRoute, TestContext.Current.CancellationToken);
            var published = CreateHistory(found: true);
            history.Players = published.Players;
            history.Found = true;
            history.Data = published.Data;
            using var game = await PollUntilReadyAsync(client, gameRoute);
            using var match = await PollUntilReadyAsync(client, matchRoute);

            // Assert
            Assert.Equal(HttpStatusCode.Accepted, waitingForMatch.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, waitingForGame.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(2), waitingForMatch.Headers.RetryAfter?.Delta);
            var summary = await ReadAsync<GameAnalysisPayload>(game);
            Assert.Equal(_firstGame, summary.GameId);
            Assert.Empty(summary.Decisions);
            Assert.Equal(_matchId, (await ReadAsync<MatchAnalysisViewPayload>(match)).MatchId);
            Assert.Equal(1, mars.AnalysisCount);
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, null, HttpStatusCode.UnprocessableEntity, "INVALID_HISTORY")]
        [InlineData(HttpStatusCode.ServiceUnavailable, 7, HttpStatusCode.ServiceUnavailable, "ANALYSIS_UNAVAILABLE")]
        public async Task AFailedAnalysisIsReportedOnceAndThenRunsAgain(HttpStatusCode marsStatus, int? retryAfter, HttpStatusCode expectedStatus, string expectedCode)
        {
            // Arrange
            var mars = new MarsAnalysisStub();
            mars.EnqueueError(marsStatus, retryAfter);
            mars.EnqueueMatchAnalysis(CreateMatchAnalysis());
            await using var factory = CreateFactory(mars, CreateHistory(found: true));
            using var client = factory.CreateClient();

            // Act
            using var started = await client.GetAsync(MatchRoute(_white), TestContext.Current.CancellationToken);
            using var failed = await PollWhilePendingAsync(client, MatchRoute(_white));
            using var restarted = await client.GetAsync(MatchRoute(_white), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            Assert.Equal(expectedStatus, failed.StatusCode);
            Assert.Equal(expectedCode, (await ReadAsync<RequestErrorPayload>(failed)).Code);
            Assert.Equal(retryAfter, (int?)failed.Headers.RetryAfter?.Delta?.TotalSeconds);
            Assert.Equal(HttpStatusCode.Accepted, restarted.StatusCode);
        }

        private WebApplicationFactory<Program> CreateFactory(MarsAnalysisStub mars, MatchHistoryResponseContract history,
            IMatchSessionRepository? sessions = null)
        {
            var repository = new Mock<IRepositoryClient>();
            repository.Setup(client => client.GetMatchHistoryAsync(_matchId, It.IsAny<CancellationToken>())).ReturnsAsync(history);
            return _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.AddSingleton(repository.Object);
                services.AddSingleton<IAnalysisCache>(_cache);
                if (sessions != null)
                {
                    services.AddSingleton(sessions);
                }

                services.AddHttpClient(MarsAnalysisClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => mars);
            }));
        }

        private MatchHistoryResponseContract CreateHistory(bool found)
        {
            return new MatchHistoryResponseContract
            {
                MatchId = _matchId,
                Found = found,
                Format = HistoryFormat.MAT,
                Data = found ? EncodeHistory() : null,
                Variant = MatchVariant.Backgammon,
                Modus = MatchModus.Ranked,
                Type = MatchType.SevenPointGame,
                Players =
                [
                    new MatchParticipantContract { PlayerId = _white, RatingChange = 8.5 },
                    new MatchParticipantContract { PlayerId = _black, RatingChange = -8.5 },
                ],
            };
        }

        private string EncodeHistory()
        {
            var text = $"""
                ;[Match '{_matchId}']
                ;[Player 1 White Checkers '{_white}']
                ;[Player 2 Black Checkers '{_black}']
                ;[Length '2']
                ;[Black Match Award '6']
                ;[Game '{_firstGame}']
                ;[Player 1 White Checkers '{_white}']
                ;[Player 2 Black Checkers '{_black}']
                ;[Game Modus 'Backgammon']
                ;[Winner '{_white}']
                ;[Points '1']
                ;[Game '{_secondGame}']
                ;[Player 1 White Checkers '{_white}']
                ;[Player 2 Black Checkers '{_black}']
                ;[Game Modus 'Backgammon']
                ;[Winner '{_black}']
                ;[Points '1']
                """;
            var parser = new MATParser();
            return Convert.ToBase64String(parser.EncodeBinary(text));
        }

        private MatchAnalysisPayload CreateMatchAnalysis()
        {
            var first = CreateGame(_firstGame, 1, 0);
            var second = CreateGame(_secondGame, 0, 1);
            return MatchAnalysisPayload.FromGames(_matchId, [first, second]);
        }

        private GameAnalysisPayload CreateGame(Guid gameId, int whitePoints, int blackPoints)
        {
            var white = new PlayerAnalysisSummaryContract
            {
                PlayerId = _white,
                Points = whitePoints,
                CheckerEquityLoss = 0.05,
                Checker = new DecisionClassCountsContract { Error = 1 },
            };
            var black = new PlayerAnalysisSummaryContract { PlayerId = _black, Points = blackPoints, CheckerEquityLoss = 0.02 };
            return new GameAnalysisPayload
            {
                GameId = gameId,
                Modus = GameModus.Backgammon,
                Version = "Backgammon:net/1ply/t1",
                White = white,
                Black = black,
                Decisions =
                [
                    new DecisionAnalysisContract
                    {
                        Kind = DecisionKind.Checker, TurnIndex = 0, IsWhite = true, Counted = true,
                        Class = DecisionClass.Error, BoardBefore = new BoardModelContract { Fields = new int[24] },
                    },
                    new DecisionAnalysisContract { Kind = DecisionKind.Checker, TurnIndex = 1, IsWhite = false },
                    new DecisionAnalysisContract { Kind = DecisionKind.Checker, TurnIndex = 2, IsWhite = true },
                    new DecisionAnalysisContract { Kind = DecisionKind.Cube, TurnIndex = 3, IsWhite = false },
                ],
            };
        }

        private string MatchRoute(Guid playerId)
        {
            return $"/game/api/analysis/matches/{_matchId}?playerId={playerId}";
        }

        private string MatchSummaryRoute(Guid playerId)
        {
            return $"/game/api/analysis/matches/{_matchId}/summary?playerId={playerId}";
        }

        private string GameRoute(Guid gameId, Guid playerId)
        {
            return $"/game/api/analysis/matches/{_matchId}/games/{gameId}?playerId={playerId}";
        }

        private string GameSummaryRoute(Guid playerId)
        {
            return $"/game/api/analysis/matches/{_matchId}/games/{_firstGame}/summary?playerId={playerId}";
        }

        private static async Task<HttpResponseMessage> PollUntilReadyAsync(HttpClient client, string route)
        {
            var response = await PollWhilePendingAsync(client, route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return response;
        }

        private static async Task<HttpResponseMessage> PollWhilePendingAsync(HttpClient client, string route)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
                var isPending = response.StatusCode == HttpStatusCode.Accepted && DateTime.UtcNow < deadline;
                if (!isPending)
                {
                    return response;
                }

                response.Dispose();
                await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
            }
        }

        private static async Task<T> ReadAsync<T>(HttpResponseMessage response) where T : ResponsePayload
        {
            var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return JsonConvert.DeserializeObject<ResponseContract<T>>(json)!.Payload;
        }
    }
}
