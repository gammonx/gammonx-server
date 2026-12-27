using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Analysis;
using GammonX.Server.Http;
using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GammonX.Server.Tests.Analysis
{
    public class DistAnalysisCacheTests
    {
        [Fact]
        public async Task AMatchAnalysisIsWrittenCompressedAndReadBack()
        {
            // Arrange
            var api = new CacheApiStub();
            var cache = CreateCache(api);
            var matchId = Guid.NewGuid();
            var playerId = Guid.NewGuid();
            var decision = new DecisionAnalysisContract
            {
                TurnIndex = 3,
                Counted = true,
                Class = DecisionClass.Blunder,
                BoardBefore = new BoardModelContract { Fields = new int[24], HomeBarCountBlack = 1 },
            };
            var analysis = new MatchAnalysisPayload
            {
                MatchId = matchId,
                White = new PlayerAnalysisSummaryContract { PlayerId = playerId, CheckerEquityLoss = 0.125 },
                Games = [new GameAnalysisPayload { GameId = Guid.NewGuid(), Decisions = [decision] }],
            };

            // Act
            var miss = await cache.GetMatchAsync(matchId, "v1", TestContext.Current.CancellationToken);
            await cache.SetMatchAsync(matchId, "v1", analysis, TestContext.Current.CancellationToken);
            var hit = await cache.GetMatchAsync(matchId, "v1", TestContext.Current.CancellationToken);

            // Assert
            Assert.Null(miss);
            Assert.Equal(["analysis/get", "analysis/put", "analysis/get"], api.Paths);
            Assert.NotNull(hit);
            Assert.Equal((matchId, playerId, 0.125), (hit.MatchId, hit.White.PlayerId, hit.White.CheckerEquityLoss));
            var restored = Assert.Single(Assert.Single(hit.Games).Decisions);
            Assert.Equal(3, restored.TurnIndex);
            Assert.Equal(1, restored.BoardBefore?.HomeBarCountBlack);
        }

        [Fact]
        public async Task AFailingCacheApiIsAMiss()
        {
            // Arrange
            var api = new CacheApiStub { Status = HttpStatusCode.InternalServerError };
            var cache = CreateCache(api);

            // Act
            var result = await cache.GetMatchAsync(Guid.NewGuid(), "v1", TestContext.Current.CancellationToken);

            // Assert
            Assert.Null(result);
        }

        [Fact]
        public async Task AGameAnalysisIsSharedAcrossInstancesUnderItsOwnVersionKey()
        {
            // Arrange
            var api = new CacheApiStub();
            var writer = CreateCache(api);
            var reader = CreateCache(api);
            var matchId = Guid.NewGuid();
            var gameId = Guid.NewGuid();
            var game = new GameAnalysisPayload { GameId = gameId, Modus = GameModus.Fevga };
            var token = TestContext.Current.CancellationToken;

            // Act
            await writer.SetGameAsync(matchId, gameId, "v1", game, token);
            var cached = await reader.GetGameAsync(matchId, gameId, "v1", token);
            var otherVersion = await reader.GetGameAsync(matchId, gameId, "v2", token);
            var match = await reader.GetMatchAsync(matchId, "v1", token);

            // Assert
            Assert.NotNull(cached);
            Assert.Equal((gameId, GameModus.Fevga), (cached.GameId, cached.Modus));
            Assert.Null(otherVersion);
            Assert.Null(match);
        }

        [Fact]
        public async Task EventSummaryIsSharedSeparatelyFromTheFullMatch()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var api = new CacheApiStub();
            var writer = CreateCache(api);
            var reader = CreateCache(api);
            var summary = new MatchAnalysisViewPayload { MatchId = Guid.NewGuid(), Version = "v" };
            summary.White.PlayerId = Guid.NewGuid();

            // Act
            await writer.SetEventSummaryAsync(summary, token);
            var cached = await reader.GetEventSummaryAsync(summary.MatchId, token);

            // Assert
            Assert.Equal(summary.White.PlayerId, cached?.White.PlayerId);
            Assert.Null(await reader.GetMatchAsync(summary.MatchId, summary.Version, token));
        }

        [Fact]
        public async Task OnlyOneCacheClientOwnsAGameUntilRelease()
        {
            // Arrange
            var api = new CacheApiStub();
            var first = CreateCache(api);
            var second = CreateCache(api);
            var claim = new GameAnalysisClaim(Guid.NewGuid(), Guid.NewGuid(), "v", Guid.NewGuid(), 150);
            var rival = claim with { OwnerId = Guid.NewGuid() };
            var token = TestContext.Current.CancellationToken;

            // Act
            var acquired = await first.TryClaimGameAsync(claim, token);
            var blocked = await second.TryClaimGameAsync(rival, token);
            await first.ReleaseGameAsync(claim, token);
            var next = await second.TryClaimGameAsync(rival, token);
            await first.ReleaseGameAsync(claim, token);

            // Assert
            Assert.True(acquired);
            Assert.False(blocked);
            Assert.True(next);
            Assert.False(await first.TryClaimGameAsync(claim, token));
        }

        private static DistAnalysisCache CreateCache(CacheApiStub api)
        {
            var services = new ServiceCollection();
            services.AddHttpClient(nameof(LobbyClient), client => client.BaseAddress = new Uri("http://localhost/"))
                .ConfigurePrimaryHttpMessageHandler(() => api);
            var provider = services.BuildServiceProvider();
            var retries = new ResilientExecutor(1, 0, CacheHttpClient.Ambiguous);
            var http = new CacheHttpClient(provider.GetRequiredService<IHttpClientFactory>(), retries);
            return new DistAnalysisCache(http);
        }

        private sealed class CacheApiStub : HttpMessageHandler
        {
            private readonly Dictionary<(Guid, string), string> _entries = [];
            private readonly Dictionary<(Guid, string), Guid> _owners = [];

            public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

            public List<string> Paths { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Paths.Add(request.RequestUri!.AbsolutePath.TrimStart('/'));
                if (Status != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(Status);
                }

                var command = await request.Content!.ReadFromJsonAsync<DistAnalysisCommand>(JsonSerializerOptions.Web, cancellationToken);
                var key = (command!.MatchId, command.Version);
                if (command.OwnerId is Guid owner)
                {
                    if (Paths[^1] == "analysis/claim")
                    {
                        if (_owners.TryGetValue(key, out var current) && current != owner)
                        {
                            return Json(HttpStatusCode.Conflict, new DistAnalysisResult(CacheOperationOutcome.Conflict));
                        }
                        _owners[key] = owner;
                    }
                    else if (Paths[^1] == "analysis/release" && _owners.GetValueOrDefault(key) == owner)
                    {
                        _owners.Remove(key);
                    }

                    return Json(HttpStatusCode.OK, new DistAnalysisResult(CacheOperationOutcome.Ok));
                }

                if (command.Data != null)
                {
                    _entries[key] = command.Data;
                    return Json(HttpStatusCode.OK, new DistAnalysisResult(CacheOperationOutcome.Ok));
                }

                return _entries.TryGetValue(key, out var data)
                    ? Json(HttpStatusCode.OK, new DistAnalysisResult(CacheOperationOutcome.Ok, data))
                    : Json(HttpStatusCode.NotFound, new DistAnalysisResult(CacheOperationOutcome.Missing));
            }

            private static HttpResponseMessage Json(HttpStatusCode status, DistAnalysisResult result)
            {
                return new HttpResponseMessage(status) { Content = JsonContent.Create(result, options: JsonSerializerOptions.Web) };
            }
        }
    }
}
