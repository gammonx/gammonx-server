using System.Net;
using System.Text.Json;

using GammonX.Engine.Services;

using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Models;
using GammonX.Server.Services;

using GammonX.Server.Tests.Http;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Http;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Bot.Mars
{
    public class MarsBotServiceTests
    {
        [Fact]
        public async Task HealthProbeDelegatesToMarsClient()
        {
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, "healthy")));
            using var client = MarsStubs.CreateClient(handler, 1);
            var botService = new MarsBotService(client);

            var result = await botService.IsHealthyAsync(CancellationToken.None);

            Assert.True(result);
            Assert.Equal("https://mars.test/health", handler.RequestUris.Single()?.ToString());
        }

        [Fact]
        public async Task ExpertMoveFallsBackToHardAfterOneAttemptWithDefaultOptions()
        {
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Mars timed out")),
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, MarsStubs.MoveResponse)));
            using var client = MarsStubs.CreateClient(handler, new BotServiceOptions().MAX_RETRY_ATTEMPTS);
            var botService = new MarsBotService(client);
            var (matchSession, botPlayerId) = CreateExpertSession();

            var result = await botService.GetNextMovesAsync(matchSession, botPlayerId, CancellationToken.None);

            Assert.Empty(result.Moves);
            Assert.Equal(2, handler.RequestCount);
            Assert.Equal((int)BotLevel.Expert, GetBotLevel(handler.RequestBodies[0]));
            Assert.Equal((int)BotLevel.Hard, GetBotLevel(handler.RequestBodies[1]));
        }

        [Fact]
        public async Task ExpertMoveDoesNotFallbackForPermanentHttpFailure()
        {
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.InternalServerError, "Mars failed")));
            using var client = MarsStubs.CreateClient(handler, 1);
            var botService = new MarsBotService(client);
            var (matchSession, botPlayerId) = CreateExpertSession();

            var exception = await Assert.ThrowsAsync<BadHttpRequestException>(() =>
                botService.GetNextMovesAsync(matchSession, botPlayerId, CancellationToken.None));

            Assert.Contains("Mars failed", exception.Message);
            Assert.Equal(1, handler.RequestCount);
        }

        [Fact]
        public async Task MoveEvaluationSendsOnlyUnusedDiceAfterPartialTurn()
        {
            // Arrange
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, MarsStubs.MoveResponse)));
            using var client = MarsStubs.CreateClient(handler, 1);
            var bot = new MarsBotService(client);
            var (match, botId) = CreateExpertSession();
            var game = match.GetGameSession(match.GameRound)!;
            game.SetDiceRolls([2, 1], false);
            var move = game.GetLegalMoveSequences(match.Player1.Id == botId).First().Moves[0];
            match.MoveCheckers(botId, move.From, move.To);
            var remaining = Assert.Single(game.DiceRolls, roll => !roll.Used).Roll;

            // Act
            await bot.GetNextMovesAsync(match, botId, TestContext.Current.CancellationToken);

            // Assert
            using var body = JsonDocument.Parse(Assert.Single(handler.RequestBodies));
            var sent = Assert.Single(body.RootElement.GetProperty("rolls").EnumerateArray());
            Assert.Equal(remaining, sent.GetInt32());
        }

        [Fact]
        public async Task ExpertMoveDoesNotFallbackAfterCallerCancellation()
        {
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, MarsStubs.MoveResponse)));
            using var client = MarsStubs.CreateClient(handler, 1);
            var botService = new MarsBotService(client);
            var (matchSession, botPlayerId) = CreateExpertSession();
            using var cancellationTokenSource = new CancellationTokenSource();
            cancellationTokenSource.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                botService.GetNextMovesAsync(matchSession, botPlayerId, cancellationTokenSource.Token));

            Assert.Equal(0, handler.RequestCount);
        }

        [Fact]
        public async Task HardFallbackTimeoutIsNotRetriedWithDefaultOptions()
        {
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Expert timed out")),
                _ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Hard timed out")),
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, MarsStubs.MoveResponse)));
            using var client = MarsStubs.CreateClient(handler, new BotServiceOptions().MAX_RETRY_ATTEMPTS);
            var botService = new MarsBotService(client);
            var (matchSession, botPlayerId) = CreateExpertSession();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                botService.GetNextMovesAsync(matchSession, botPlayerId, CancellationToken.None));

            Assert.Equal(2, handler.RequestCount);
            Assert.Equal((int)BotLevel.Expert, GetBotLevel(handler.RequestBodies[0]));
            Assert.Equal((int)BotLevel.Hard, GetBotLevel(handler.RequestBodies[1]));
        }

        [Fact]
        public async Task ExpertMoveDoesNotRetryOrFallbackWhenCallerCancelsDuringRequest()
        {
            using var cancellationTokenSource = new CancellationTokenSource();
            var handler = new ScriptedHttpMessageHandler(token =>
            {
                cancellationTokenSource.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(token);
            });
            using var client = MarsStubs.CreateClient(handler, new BotServiceOptions().MAX_RETRY_ATTEMPTS);
            var botService = new MarsBotService(client);
            var (matchSession, botPlayerId) = CreateExpertSession();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                botService.GetNextMovesAsync(matchSession, botPlayerId, cancellationTokenSource.Token));

            Assert.Equal(1, handler.RequestCount);
        }

        [Theory]
        [InlineData(MatchType.SevenPointGame, 7)]
        [InlineData(MatchType.FivePointGame, 5)]
        [InlineData(MatchType.CashGame, null)]
        public async Task MoveEvaluationSendsTheMatchScoreOnlyInMatchPlay(MatchType matchType, int? expectedPointsAway)
        {
            // Arrange
            var handler = new ScriptedHttpMessageHandler(
                _ => Task.FromResult(MarsStubs.JsonResponse(HttpStatusCode.OK, MarsStubs.MoveResponse)));
            using var client = MarsStubs.CreateClient(handler, 1);
            var bot = new MarsBotService(client);
            var (match, botId) = CreateExpertSession(matchType);
            var game = match.GetGameSession(match.GameRound)!;
            game.SetDiceRolls([2, 1], match.Player1.Id == botId);

            // Act
            await bot.GetNextMovesAsync(match, botId, TestContext.Current.CancellationToken);

            // Assert
            using var body = JsonDocument.Parse(Assert.Single(handler.RequestBodies));
            var hasPlayerScore = body.RootElement.TryGetProperty("pointsAwayPlayer", out var pointsAwayPlayer);
            var hasOpponentScore = body.RootElement.TryGetProperty("pointsAwayOpp", out var pointsAwayOpp);
            Assert.Equal(expectedPointsAway.HasValue, hasPlayerScore);
            Assert.Equal(expectedPointsAway.HasValue, hasOpponentScore);
            if (expectedPointsAway.HasValue)
            {
                Assert.Equal(expectedPointsAway.Value, pointsAwayPlayer.GetInt32());
                Assert.Equal(expectedPointsAway.Value, pointsAwayOpp.GetInt32());
            }
        }

        private static int GetBotLevel(string requestBody)
        {
            using var document = JsonDocument.Parse(requestBody);
            return document.RootElement.GetProperty("botLevel").GetInt32();
        }

        private static (IMatchSessionModel MatchSession, Guid BotPlayerId) CreateExpertSession(MatchType matchType = MatchType.CashGame)
        {
            var diceFactory = new DiceServiceFactory();
            var gameSessionFactory = new GameSessionFactory(diceFactory);
            var matchSessionFactory = new MatchSessionFactory(gameSessionFactory);
            var matchSession = matchSessionFactory.Create(
                Guid.NewGuid(),
                new QueueKey(MatchVariant.Backgammon, MatchModus.Bot, matchType, BotLevel.Expert));

            var player = SessionUtils.CreatePlayerConnection();
            var botPlayer = new PlayerConnection(Guid.NewGuid());
            botPlayer.SetConnectionId(WellKnownBotPlayers.ConnectionId);
            matchSession.JoinSession(player);
            matchSession.JoinSession(botPlayer);
            matchSession.Player1.AcceptNextGame();
            matchSession.Player2.AcceptNextGame();
            matchSession.StartMatch(botPlayer.Id);

            return (matchSession, botPlayer.Id);
        }
    }
}
