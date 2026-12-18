using GammonX.Models.Contracts;
using GammonX.Engine.Services;

using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Controllers;
using GammonX.Server.Models;
using GammonX.Server.Repository;
using GammonX.Server.Services;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

using Moq;

using Newtonsoft.Json;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Controllers
{
	[Collection(MatchServerCollection.Name)]
	public class MatchesControllerTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncDisposable
	{
		private readonly WebApplicationFactory<Program> _factory;
		private readonly IServiceProvider _serviceProvider;
		private readonly Guid _player1Id = Guid.NewGuid();
		private readonly Guid _player2Id = Guid.NewGuid();

		public MatchesControllerTests(WebApplicationFactory<Program> factory)
		{
			_factory = factory.WithWebHostBuilder(builder =>
				builder.ConfigureServices(services => services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>()));
			_serviceProvider = _factory.Services;
			Assert.NotNull(_serviceProvider);
			Assert.NotNull(_factory);
		}

		/// <inheritdoc />
		public async ValueTask DisposeAsync()
		{
			// Each test builds its own host; stopping it ends its workers, which would otherwise keep polling the
			// distributed cache and slow down every later test.
			await _factory.DisposeAsync();
			GC.SuppressFinalize(this);
		}

		[Theory]
		[InlineData("http://localhost:8081", true)]
		[InlineData("https://other.example", false)]
		public async Task JoinPreflightOnlyAllowsLocalExpoOrigins(string origin, bool allowed)
		{
			// Arrange
			using var client = _factory.CreateClient();
			using var request = new HttpRequestMessage(HttpMethod.Options, "/game/api/matches/join");
			request.Headers.Add("Origin", origin);
			request.Headers.Add("Access-Control-Request-Method", "POST");
			request.Headers.Add("Access-Control-Request-Headers", "content-type");

			// Act
			using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

			// Assert
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
			Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
			if (allowed)
			{
				Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
				Assert.Contains("POST", response.Headers.GetValues("Access-Control-Allow-Methods").Single());
				Assert.Contains("Content-Type", response.Headers.GetValues("Access-Control-Allow-Headers").Single());
			}
		}

		[Fact]
		public async Task ControllerRequestsWakeTheWorkersButHealthChecksDoNot()
		{
			// Arrange
			var token = TestContext.Current.CancellationToken;
			var clock = new ManualClock();
			var idleTimeout = TimeSpan.FromMinutes(10);
			var gate = new WorkerActivityGate(clock, idleTimeout);
			await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
			{
				services.AddSingleton(gate);
				// Without registered checks the health endpoint answers without contacting the bot services or queues.
				services.Configure<HealthCheckServiceOptions>(options => options.Registrations.Clear());
			}));
			using var client = factory.CreateClient();
			clock.Advance(idleTimeout);

			// Act
			using var health = await client.GetAsync("/game/health", token);
			var activeAfterHealthCheck = gate.IsActive;
			using var matches = await client.GetAsync("/game/api/matches", token);

			// Assert
			Assert.Equal(HttpStatusCode.OK, health.StatusCode);
			Assert.False(activeAfterHealthCheck);
			Assert.Equal(HttpStatusCode.OK, matches.StatusCode);
			Assert.True(gate.IsActive);
		}

		[Theory]
		[InlineData(false, null)]
		[InlineData(true, null)]
		[InlineData(true, BotLevel.Unknown)]
		[InlineData(true, (BotLevel)(-1))]
		[InlineData(true, (BotLevel)4)]
		[InlineData(true, (BotLevel)int.MinValue)]
		[InlineData(true, (BotLevel)int.MaxValue)]
		public async Task BotQueueRejectsMissingOrInvalidBotLevel(bool includeBotLevel, BotLevel? botLevel)
		{
			using var client = _factory.CreateClient();
			var playerId = Guid.NewGuid();
			var request = new Dictionary<string, object?>
			{
				["playerId"] = playerId,
				["matchVariant"] = MatchVariant.Backgammon,
				["matchModus"] = MatchModus.Bot,
				["matchType"] = MatchType.CashGame,
			};
			if (includeBotLevel)
			{
				request["botLevel"] = botLevel;
			}

			using var response = await client.PostAsJsonAsync("/game/api/matches/join", request, TestContext.Current.CancellationToken);
			var resultJson = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse = JsonConvert.DeserializeObject<ResponseContract<RequestErrorPayload>>(resultJson);

			Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
			Assert.NotNull(joinResponse);
			Assert.Equal("ERROR", joinResponse.Type);
			Assert.Equal("JOIN_ERROR", joinResponse.Payload.Code);
			Assert.Equal("bot level must be specified in order to join this queue", joinResponse.Payload.Message);

			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Bot);
			var participating = await matchmakingService.HasPendingParticipationAsync(playerId, TestContext.Current.CancellationToken);
			Assert.False(participating);
		}

		[Theory]
		[InlineData(BotLevel.Easy)]
		[InlineData(BotLevel.Medium)]
		[InlineData(BotLevel.Hard)]
		[InlineData(BotLevel.Expert)]
		public async Task BotQueuePreservesRequestedBotLevel(BotLevel botLevel)
		{
			using var client = _factory.CreateClient();
			var request = new JoinRequest(Guid.NewGuid(), MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame, botLevel);

			using var response = await client.PostAsJsonAsync("/game/api/matches/join", request, TestContext.Current.CancellationToken);
			var resultJson = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson);

			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.NotNull(joinResponse);
			Assert.Equal("OK", joinResponse.Type);
			// The bot lobby exists at once, but clients still receive a queue ID and resolve the match on their first poll.
			Assert.NotNull(joinResponse.Payload.QueueId);
			Assert.Null(joinResponse.Payload.MatchId);
			Assert.Equal(TicketStatus.WaitingForOpponent, joinResponse.Payload.Status);

			var status = await client.PollAsync(request.PlayerId, joinResponse.Payload.QueueId.Value, MatchModus.Bot);
			Assert.Equal(TicketStatus.OpponentFound, status.Status);
			Assert.NotNull(status.MatchId);

			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Bot);
			var lobby = await matchmakingService.FindLobbyAsync(status.MatchId.Value, TestContext.Current.CancellationToken);
			Assert.NotNull(lobby);
			Assert.Equal(request.PlayerId, lobby.Player1.Id);
			Assert.Equal(botLevel, lobby.QueueKey.BotLevel);
			var removed = await matchmakingService.RemoveLobbyAsync(lobby.MatchId, release: true, cancellationToken: TestContext.Current.CancellationToken);
			Assert.True(removed);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task NormalQueueAcceptsMissingBotLevel(bool includeBotLevel)
		{
			using var client = _factory.CreateClient();
			var playerId = Guid.NewGuid();
			var request = new Dictionary<string, object?>
			{
				["playerId"] = playerId,
				["matchVariant"] = MatchVariant.Backgammon,
				["matchModus"] = MatchModus.Normal,
				["matchType"] = MatchType.CashGame,
			};
			if (includeBotLevel)
			{
				request["botLevel"] = null;
			}

			using var response = await client.PostAsJsonAsync("/game/api/matches/join", request, TestContext.Current.CancellationToken);
			var resultJson = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson);

			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.NotNull(joinResponse);
			Assert.Equal("OK", joinResponse.Type);
			Assert.NotNull(joinResponse.Payload.QueueId);

			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Normal);
			var entry = await matchmakingService.FindPendingAsync(playerId, joinResponse.Payload.QueueId.Value, renew: false, TestContext.Current.CancellationToken);
			Assert.NotNull(entry);
			Assert.Equal(BotLevel.Unknown, entry.QueueKey.BotLevel);
			await matchmakingService.LeaveQueueAsync(entry, TestContext.Current.CancellationToken);
		}

		[Theory]
		[InlineData(MatchModus.Normal, null)]
		[InlineData(MatchModus.Normal, BotLevel.Hard)]
		[InlineData(MatchModus.Ranked, BotLevel.Hard)]
		public async Task TwoPlayersCanJoinAndCreateLobbyAsync(MatchModus modus, BotLevel? secondPlayerBotLevel)
		{
			var client = _factory.CreateClient();
			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(modus);

			var player1 = CreatePlayer(_player1Id, MatchVariant.Backgammon, modus);
			var player2 = player1 with { PlayerId = _player2Id, BotLevel = secondPlayerBotLevel };
			// join player 1
			var response1 = await client.PostAsJsonAsync("/game/api/matches/join", player1, TestContext.Current.CancellationToken);
			var resultJson1 = await response1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse1 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson1);
			var joinPayload1 = joinResponse1?.Payload;
			Assert.NotNull(joinPayload1);
			Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload1.Status);
			Assert.Null(joinPayload1.MatchId);
			Assert.NotNull(joinPayload1.QueueId);
			// status for player 1
			var statusRequest1 = new StatusRequest(_player1Id, modus);
			var statusResponse1 = await client.PostAsJsonAsync($"/api/matches/queues/{joinPayload1.QueueId}", statusRequest1, TestContext.Current.CancellationToken);
			var statusJson1 = await statusResponse1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			Assert.NotNull(statusJson1);
			var statusContract1 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(statusJson1);
			Assert.NotNull(statusContract1);
			Assert.Equal(TicketStatus.WaitingForOpponent, statusContract1.Payload.Status);
			Assert.Null(statusContract1.Payload.MatchId);
			Assert.NotNull(statusContract1.Payload.QueueId);
			// join player 2
			var response2 = await client.PostAsJsonAsync("/game/api/matches/join", player2, TestContext.Current.CancellationToken);
			var resultJson2 = await response2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse2 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson2);
			var joinPayload2 = joinResponse2?.Payload;
			Assert.NotNull(joinPayload2);
			Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload2.Status);
			Assert.Null(joinPayload2.MatchId);
			Assert.NotNull(joinPayload2.QueueId);

			Assert.NotNull(joinPayload1.QueueId);
			Assert.NotNull(joinPayload2.QueueId);
			var elapsed = Stopwatch.StartNew();
			var result1 = await client.PollAsync(player1.PlayerId, joinPayload1.QueueId.Value, modus);
			while (result1.Status == TicketStatus.WaitingForOpponent && elapsed.Elapsed < TimeSpan.FromSeconds(10))
			{
				await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
				result1 = await client.PollAsync(player1.PlayerId, joinPayload1.QueueId.Value, modus);
			}

			var result2 = await client.PollAsync(player2.PlayerId, joinPayload2.QueueId.Value, modus);
			Assert.Equal(TicketStatus.OpponentFound, result1.Status);
			Assert.Equal(TicketStatus.OpponentFound, result2.Status);
			Assert.Equal(result1.MatchId, result2.MatchId);
			var matchId = result1.MatchId;
			Assert.NotNull(matchId);

			var token = TestContext.Current.CancellationToken;
			var lobby = await matchmakingService.FindLobbyAsync(matchId.Value, token);
			Assert.NotNull(lobby);
			Assert.Equal(BotLevel.Unknown, lobby.QueueKey.BotLevel);

			var removed = await matchmakingService.RemoveLobbyAsync(matchId.Value, release: true, cancellationToken: token);
			var removedLobby = await matchmakingService.FindLobbyAsync(matchId.Value, token);
			var removedAgain = await matchmakingService.RemoveLobbyAsync(matchId.Value, release: true, cancellationToken: token);
			Assert.True(removed);
			Assert.Null(removedLobby);
			Assert.False(removedAgain);
		}

		[Theory]
		[InlineData(MatchModus.Normal)]
		[InlineData(MatchModus.Ranked)]
		public async Task RetriedJoinReturnsTheOriginalTicket(MatchModus modus)
		{
			var player1 = CreatePlayer(_player1Id, MatchVariant.Backgammon, modus);
			var player2 = CreatePlayer(_player2Id, MatchVariant.Backgammon, modus);
			var queueKey = new QueueKey(MatchVariant.Backgammon, modus, MatchType.CashGame, BotLevel.Hard);
			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(modus);

			var first = await matchmakingService.JoinQueueAsync(player1.PlayerId, queueKey, TestContext.Current.CancellationToken);
			var second = await matchmakingService.JoinQueueAsync(player2.PlayerId, queueKey, TestContext.Current.CancellationToken);

			Assert.Equal(first.Id, (await matchmakingService.JoinQueueAsync(player1.PlayerId, queueKey, TestContext.Current.CancellationToken)).Id);
			Assert.Equal(second.Id, (await matchmakingService.JoinQueueAsync(player2.PlayerId, queueKey, TestContext.Current.CancellationToken)).Id);

			// The distributed queue outlives this host; leave it so a later test cannot be paired with these tickets.
			await matchmakingService.LeaveQueueAsync(first, TestContext.Current.CancellationToken);
			await matchmakingService.LeaveQueueAsync(second, TestContext.Current.CancellationToken);
		}

		[Theory]
		[InlineData(MatchModus.Normal)]
		[InlineData(MatchModus.Ranked)]
		public async Task RetriedJoinAfterPairingReturnsTheQueueId(MatchModus modus)
		{
			// Arrange
			var token = TestContext.Current.CancellationToken;
			using var client = _factory.CreateClient();
			var player1 = CreatePlayer(_player1Id, MatchVariant.Backgammon, modus);
			var player2 = CreatePlayer(_player2Id, MatchVariant.Backgammon, modus);
			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(modus);
			using var firstJoin = await client.PostAsJsonAsync("/game/api/matches/join", player1, token);
			using var secondJoin = await client.PostAsJsonAsync("/game/api/matches/join", player2, token);
			var queueId = ReadPayload(await firstJoin.Content.ReadAsStringAsync(token)).QueueId!.Value;
			await matchmakingService.MatchQueuedPlayersAsync(token);
			var matchId = (await client.PollAsync(player1.PlayerId, queueId, modus)).MatchId;

			// Act
			using var retry = await client.PostAsJsonAsync("/game/api/matches/join", player1, token);
			var payload = ReadPayload(await retry.Content.ReadAsStringAsync(token));
			var status = await client.PollAsync(player1.PlayerId, payload.QueueId!.Value, modus);

			// Assert
			Assert.Equal(TicketStatus.WaitingForOpponent, payload.Status);
			Assert.Equal(queueId, payload.QueueId);
			Assert.Null(payload.MatchId);
			Assert.NotNull(matchId);
			Assert.Equal(TicketStatus.OpponentFound, status.Status);
			Assert.Equal(matchId, status.MatchId);
		}

		[Theory]
		[InlineData(MatchModus.Normal)]
		[InlineData(MatchModus.Ranked)]
		public async Task MatchedPlayerCannotJoinAnotherMode(MatchModus modus)
		{
			var player1 = CreatePlayer(_player1Id, MatchVariant.Backgammon, modus);
			var player2 = CreatePlayer(_player2Id, MatchVariant.Backgammon, modus);
			var queueKey = new QueueKey(MatchVariant.Backgammon, modus, MatchType.CashGame, BotLevel.Hard);
			var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(modus);
			// join queue
			await matchmakingService.JoinQueueAsync(player1.PlayerId, queueKey, TestContext.Current.CancellationToken);
			await matchmakingService.JoinQueueAsync(player2.PlayerId, queueKey, TestContext.Current.CancellationToken);
			// get a match
			await matchmakingService.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
			// An active participation still holds the human reservation.
			var bot = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Bot);
			await Assert.ThrowsAsync<InvalidOperationException>(() => bot.JoinQueueAsync(player1.PlayerId, queueKey with { MatchModus = MatchModus.Bot }, TestContext.Current.CancellationToken));
			await Assert.ThrowsAsync<InvalidOperationException>(() => bot.JoinQueueAsync(player2.PlayerId, queueKey with { MatchModus = MatchModus.Bot }, TestContext.Current.CancellationToken));
		}

        [Fact]
        public async Task KnownPlayersCanJoinRankedMatch()
        {
            var player1Id = Guid.NewGuid();
            var player2Id = Guid.NewGuid();
            var player1 = CreatePlayer(player1Id, MatchVariant.Tavli, MatchModus.Ranked);
            var player2 = CreatePlayer(player2Id, MatchVariant.Tavli, MatchModus.Ranked);
            var queueKey = new QueueKey(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);
            var matchmakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Ranked);
            // join queue and fetch rating
            await matchmakingService.JoinQueueAsync(player1.PlayerId, queueKey, TestContext.Current.CancellationToken);
            await matchmakingService.JoinQueueAsync(player2.PlayerId, queueKey, TestContext.Current.CancellationToken);
        }

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task QueueRequestObservesLobbyPublishedDuringLookup(bool cancel)
		{
			// Arrange
			var mode = new MatchDuringQueueLookup(publishAfterRead: cancel);
			var games = new GameSessionFactory(new DiceServiceFactory());
			var sessions = new LocalMatchSessionRepository(new MatchSessionFactory(games));
			var services = new ServiceCollection()
				.AddKeyedSingleton<IMatchmakingService>(MatchModus.Normal, mode)
				.AddSingleton<IMatchmakingService>(mode)
				.AddSingleton<IMatchSessionRepository>(sessions)
				.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>()
				.AddSingleton<ICancellationTokenService, LocalCancelTokenService>()
				.AddSingleton(Mock.Of<IMatchEventDelivery>())
				.AddSingleton<LobbyCleanupService>();
			await using var provider = services.BuildServiceProvider();
			var controller = CreateController(provider);
			var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
			var first = await mode.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
			var second = await mode.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
			var request = new StatusRequest(first.PlayerId, MatchModus.Normal);

			// Act
			var result = cancel ? await controller.CancelAsync(first.Id, request) : await controller.GetStatusAsync(first.Id, request);

			// Assert
			if (cancel)
			{
				// The ticket was claimed during the lookup; cancelling its queue ID keeps the lobby the client joins next.
				var error = Assert.IsType<ResponseContract<RequestErrorPayload>>(Assert.IsType<BadRequestObjectResult>(result).Value);
				Assert.Equal("QUEUE_ERROR", error.Payload.Code);
				Assert.Single(mode.GetMatchLobbies());
			}
			else
			{
				var status = Assert.IsType<ResponseContract<RequestTicketPayload>>(Assert.IsType<OkObjectResult>(result).Value);
				Assert.NotNull(status.Payload.MatchId);
				Assert.True(mode.TryFindMatchLobby(second.Id, out var lobby));
				Assert.Equal(TicketStatus.OpponentFound, status.Payload.Status);
				Assert.Equal(lobby!.MatchId, status.Payload.MatchId);
			}
		}

        [Fact]
        public async Task OnlyTheParticipantCanReadOrCancelTheirTicket()
        {
            // Arrange
            var mode = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Normal);
            var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
            var entry = await mode.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
            var controller = CreateController(_serviceProvider);
            var stranger = new StatusRequest(Guid.NewGuid(), key.MatchModus);
            var lastSeen = entry.LastSeenUtc;

            // Act
            var poll = await controller.GetStatusAsync(entry.Id, stranger);
            var cancel = await controller.CancelAsync(entry.Id, stranger);

            // Assert
            Assert.IsType<BadRequestObjectResult>(poll);
            Assert.IsType<BadRequestObjectResult>(cancel);
            Assert.Equal(lastSeen, entry.LastSeenUtc);
            using var client = _factory.CreateClient();
            using var cancelled = await client.PostAsJsonAsync($"/game/api/matches/queues/{entry.Id}/cancel",
                new StatusRequest(entry.PlayerId, key.MatchModus), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

            var botRequest = new JoinRequest(entry.PlayerId, key.MatchVariant, MatchModus.Bot, key.MatchType, BotLevel.Hard);
            async Task<Guid?> JoinBotAsync()
            {
                using var response = await client.PostAsJsonAsync("/game/api/matches/join", botRequest, TestContext.Current.CancellationToken);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                return JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(body)!.Payload.QueueId;
            }

            var queueId = await JoinBotAsync();
            Assert.NotNull(queueId);
            Assert.Equal(queueId, await JoinBotAsync());
        }

        [Fact]
        public async Task MatchedPlayerCanCancelMatchBeforeConnectingAndJoinAnotherMode()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            using var client = _factory.CreateClient();
            var playerId = Guid.NewGuid();
            var botJoin = new JoinRequest(playerId, MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame, BotLevel.Hard);
            var normalJoin = new JoinRequest(playerId, MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
            using var botResponse = await client.PostAsJsonAsync("/game/api/matches/join", botJoin, token);
            botResponse.EnsureSuccessStatusCode();
            var botBody = await botResponse.Content.ReadAsStringAsync(token);
            var botTicket = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(botBody)!.Payload;
            var botStatus = await client.PollAsync(playerId, botTicket.QueueId!.Value, MatchModus.Bot);
            using var blocked = await client.PostAsJsonAsync("/game/api/matches/join", normalJoin, token);

            // Act
            var cancelRequest = new StatusRequest(playerId, MatchModus.Bot);
            using var ticketCancel = await client.PostAsJsonAsync($"/game/api/matches/queues/{botTicket.QueueId}/cancel", cancelRequest, token);
            using var cancelled = await client.PostAsJsonAsync($"/game/api/matches/queues/{botStatus.MatchId}/cancel", cancelRequest, token);
            using var joined = await client.PostAsJsonAsync("/game/api/matches/join", normalJoin, token);

            // Assert
            // The bot lobby is published at once; without cancelling, the reservation would hold until the lobby expires.
            // Only the match ID abandons it: a paired queue ID is rejected and keeps the lobby.
            Assert.NotNull(botStatus.MatchId);
            Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, ticketCancel.StatusCode);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            var cancelBody = await cancelled.Content.ReadAsStringAsync(token);
            var discarded = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(cancelBody)!.Payload;
            Assert.Equal(TicketStatus.Discarded, discarded.Status);
            Assert.Equal(botStatus.MatchId, discarded.MatchId);
            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);

            // The distributed queue outlives this host; leave it so a later test cannot be paired with this ticket.
            var queued = ReadPayload(await joined.Content.ReadAsStringAsync(token));
            var leaveRequest = new StatusRequest(playerId, MatchModus.Normal);
            using var left = await client.PostAsJsonAsync($"/game/api/matches/queues/{queued.QueueId}/cancel", leaveRequest, token);
            Assert.Equal(HttpStatusCode.OK, left.StatusCode);
        }

        [Fact]
        public async Task UnconnectedBotLobbyBlocksOtherModesUntilItExpires()
        {
            // Arrange
            // DISTRIBUTED only retires a lobby once its deadline passed on the cache clock, which the test cannot advance.
            var cacheType = _serviceProvider.GetRequiredService<IConfiguration>()["GAME_SERVICE:CACHE_TYPE"];
            var distributed = string.Equals(cacheType, "DISTRIBUTED", StringComparison.OrdinalIgnoreCase);
            Assert.SkipWhen(distributed, "Simulates the lobby start deadline, which DISTRIBUTED checks against the cache clock.");
            var token = TestContext.Current.CancellationToken;
            using var client = _factory.CreateClient();
            var playerId = Guid.NewGuid();
            var botJoin = new JoinRequest(playerId, MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame, BotLevel.Hard);
            var normalJoin = new JoinRequest(playerId, MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
            using var botResponse = await client.PostAsJsonAsync("/game/api/matches/join", botJoin, token);
            var botTicket = ReadPayload(await botResponse.Content.ReadAsStringAsync(token));
            var botStatus = await client.PollAsync(playerId, botTicket.QueueId!.Value, MatchModus.Bot);
            var botMatchmaking = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(MatchModus.Bot);
            var lobby = await botMatchmaking.FindLobbyAsync(botStatus.MatchId!.Value, token);
            Assert.NotNull(lobby);
            var cleanup = _serviceProvider.GetRequiredService<LobbyCleanupService>();
            using var beforeExpiry = await client.PostAsJsonAsync("/game/api/matches/join", normalJoin, token);

            // Act
            await cleanup.CleanupExpiredAsync(botMatchmaking, lobby.CreatedAtUtc + MatchLobby.StartTimeout, token);
            using var afterExpiry = await client.PostAsJsonAsync("/game/api/matches/join", normalJoin, token);

            // Assert
            // The player never connected, so only the lobby's start deadline releases the reservation.
            Assert.Equal(HttpStatusCode.BadRequest, beforeExpiry.StatusCode);
            Assert.Equal(HttpStatusCode.OK, afterExpiry.StatusCode);
            var queued = ReadPayload(await afterExpiry.Content.ReadAsStringAsync(token));
            Assert.Equal(TicketStatus.WaitingForOpponent, queued.Status);
        }

		private sealed class MatchDuringQueueLookup(bool publishAfterRead) : LocalNormalMatchmakingService(new LocalPlayerConnectionRepository())
		{
			public override bool TryFindTicket(Guid queueId, out LobbyTicket? entry)
			{
				var wasPending = base.TryFindTicket(queueId, out entry);
				// Force the worker handoff at the read boundary without relying on thread scheduling.
				MatchQueuedPlayersAsync().GetAwaiter().GetResult();
				return publishAfterRead ? wasPending : base.TryFindTicket(queueId, out entry);
			}
		}

        private static MatchesController CreateController(IServiceProvider services)
		{
			// ASP.NET always supplies an HttpContext; a directly created controller needs one for the caller and abort token.
			var httpContext = new DefaultHttpContext();
			var controllerContext = new ControllerContext { HttpContext = httpContext };
			return new MatchesController(services) { ControllerContext = controllerContext };
		}

        private static RequestTicketPayload ReadPayload(string json)
		{
			var payload = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(json)?.Payload;
			Assert.NotNull(payload);
			return payload;
		}

        private static JoinRequest CreatePlayer(Guid playerId, MatchVariant variant, MatchModus queueType)
		{
			return new JoinRequest(playerId, variant, queueType, MatchType.CashGame, BotLevel.Hard);
		}
	}
}
