using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

using GammonX.Server.Analysis;
using GammonX.Server.Contracts;
using GammonX.Server.Models;
using GammonX.Server.Services;
using GammonX.Server.Tests.Stubs;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

using Moq;

using Newtonsoft.Json;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Hubs
{
	[Collection(MatchServerCollection.Name)]
	public class EndGameAndMatchIntegrationTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncDisposable
	{
		private readonly WebApplicationFactory<Program> _factory;
		private readonly Guid _player1Id = Guid.NewGuid();
		private readonly Guid _player2Id = Guid.NewGuid();
        private readonly ConcurrentQueue<(Guid GameId, GameModus Modus, int WhitePoints, int BlackPoints, int? MatchLength)> _analysisRequests = new();

		public EndGameAndMatchIntegrationTests(WebApplicationFactory<Program> factory)
		{
			_factory = factory.WithWebHostBuilder(builder =>
			{
				builder.ConfigureServices(services =>
				{
                    var analysis = new Mock<IMatchAnalysisClient>();
                    analysis.Setup(mock => mock.GetVersionAsync(It.IsAny<CancellationToken>())).ReturnsAsync("test-version");
                    analysis.Setup(mock => mock.AnalyzeGameAsync(It.IsAny<AnalyzeGameRequestContract>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync((AnalyzeGameRequestContract request, CancellationToken _) => AnalyzeGame(request));
                    services.AddSingleton(analysis.Object);

					var rankedWorker = services.Single(service => service.ImplementationType == typeof(RankedMatchmakingWorker));
					services.Remove(rankedWorker);

					var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IGameSessionFactory));
					if (descriptor != null)
					{
						services.Remove(descriptor);
					}
					services.AddSingleton<IGameSessionFactory>(new TavliEndGameSessionFactoryStub());
					descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IDiceServiceFactory));
					if (descriptor != null)
					{
						services.Remove(descriptor);
					}
					services.AddSingleton<IDiceServiceFactory>(new StartDiceServiceFactoryStub());
				});
			});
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
		[InlineData(MatchModus.Normal)]
		[InlineData(MatchModus.Ranked)]
		public async Task EndGameAndMatchIntegrationTest(MatchModus modus)
		{
			var client = _factory.CreateClient();
			var serverUri = client.BaseAddress!.ToString().TrimEnd('/');

			var player1 = new JoinRequest(_player1Id, MatchVariant.Tavli, modus, MatchType.CashGame);
			var response1 = await client.PostAsJsonAsync("/game/api/matches/join", player1, TestContext.Current.CancellationToken);
			var resultJson1 = await response1.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse1 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson1);
			var joinPayload1 = joinResponse1?.Payload;
			Assert.NotNull(joinPayload1);
			Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload1.Status);
			// Read when the connections start, after matchmaking assigned the match.
			Guid? matchId = null;
			var player1Connection = TestHelper.CreateHubConnection(_factory, serverUri, player1.PlayerId, () => matchId);

			var player2 = new JoinRequest(_player2Id, MatchVariant.Tavli, modus, MatchType.CashGame);
			var response2 = await client.PostAsJsonAsync("/game/api/matches/join", player2, TestContext.Current.CancellationToken);
			var resultJson2 = await response2.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var joinResponse2 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson2);
			var joinPayload2 = joinResponse2?.Payload;
			Assert.NotNull(joinPayload2);
			Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload2.Status);
			var player2Connection = TestHelper.CreateHubConnection(_factory, serverUri, player2.PlayerId, () => matchId);

			Assert.NotNull(joinPayload1.QueueId);
			Assert.NotNull(joinPayload2.QueueId);
			if (modus == MatchModus.Ranked)
			{
				// Queue both humans before pairing so a worker cannot assign the first arrival a bot.
				var matchmaking = _factory.Services.GetRequiredKeyedService<IMatchmakingService>(modus);
				await matchmaking.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
			}

			RequestTicketPayload? result1 = null;
			RequestTicketPayload? result2 = null;
			do
			{
                result1 = await client.PollAsync(player1.PlayerId, joinPayload1.QueueId.Value, modus);
            }
			while (result1.Status == TicketStatus.WaitingForOpponent);

			do
			{
                result2 = await client.PollAsync(player2.PlayerId, joinPayload2.QueueId.Value, modus);
            }
			while (result2.Status == TicketStatus.WaitingForOpponent);

			Assert.NotNull(result1);
			Assert.NotNull(result2);
			Assert.Equal(result1.MatchId, result2.MatchId);
			matchId = result1.MatchId;

			// ##################################################
			// ERROR
			// ##################################################

			// An assertion inside a SignalR handler is swallowed; collect the errors and report them from the test.
			var errors = new ConcurrentQueue<string>();
			player1Connection.On<object>(ServerEventTypes.ErrorEvent, response =>
			{
				errors.Enqueue($"player 1: {response}");
			});

			player2Connection.On<object>(ServerEventTypes.ErrorEvent, response =>
			{
				errors.Enqueue($"player 2: {response}");
			});

			// ##################################################
			// PLAYERS STARTING THE GAME
			// ##################################################

			player1Connection.On<object>(ServerEventTypes.GameStartedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventGameStatePayload payload)
				{
					if (payload.Modus == GameModus.Portes)
					{
						// the dices are already rolled for the first game
						Assert.Equal(GamePhase.Rolling, payload.Phase);
					}
					if (payload.Modus == GameModus.Plakoto)
					{
						Assert.Equal(GamePhase.WaitingForRoll, payload.Phase);
					}
					if (payload.Modus == GameModus.Fevga)
					{
						Assert.Equal(GamePhase.WaitingForRoll, payload.Phase);
					}
					if (payload.ActiveTurn == _player1Id)
					{
						Assert.Equal(3, payload.AllowedCommands.Length);
						if (payload.Modus == GameModus.Portes)
						{
                            Assert.Contains(ServerCommands.MoveCommand, payload.AllowedCommands);
                        }
						else
						{
                            Assert.Contains(ServerCommands.RollCommand, payload.AllowedCommands);
                        }
						Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
					else
					{
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventGameStatePayload> but got: " + response.GetType().Name);
				}
			});

			player2Connection.On<object>(ServerEventTypes.GameStartedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventGameStatePayload payload)
				{
					if (payload.Modus == GameModus.Portes)
					{
						Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
					}
					if (payload.Modus == GameModus.Plakoto)
					{
						Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
					}
					if (payload.Modus == GameModus.Fevga)
					{
						Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
					}
					if (payload.ActiveTurn == _player2Id)
					{
						Assert.Equal(3, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.RollCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
					else
					{
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventGameStatePayload> but got: " + response.GetType().Name);
				}
			});

			// ##################################################
			// PLAYERS WINING THE GAMES AND THE MATCH
			// ##################################################

            var gameEvents = new ConcurrentQueue<(Guid PlayerId, EventMatchStatePayload Payload)>();
            var matchEvents = new ConcurrentQueue<(Guid PlayerId, EventMatchStatePayload Payload)>();
            var polls = new ConcurrentQueue<Task<(MatchAnalysisViewPayload View, TimeSpan Latency)>>();
            var token = TestContext.Current.CancellationToken;

			player1Connection.On<object>(ServerEventTypes.GameEndedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventMatchStatePayload payload)
				{
                    gameEvents.Enqueue((player1.PlayerId, payload));
					if (payload.GameRound == 1)
					{
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.Equal(2, payload.Player1?.Points);
						Assert.Equal(0, payload.Player2?.Points);
						Assert.NotNull(payload.GameRounds);
						Assert.Single(payload.GameRounds);
						Assert.Equal(GameModus.Portes, payload.GameRounds[0].Modus);
						Assert.Equal(GamePhase.GameOver, payload.GameRounds[0].Phase);
						Assert.Equal(2, payload.GameRounds[0].Points);
						Assert.Equal(0, payload.GameRounds[0].GameRoundIndex);
						Assert.Equal(player1.PlayerId, payload.GameRounds[0].Winner);
						Assert.Equal(payload.Player1?.Id, payload.GameRounds[0].Winner);
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.DoesNotContain(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
					else if (payload.GameRound == 2)
					{
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.Equal(4, payload.Player1?.Points);
						Assert.Equal(0, payload.Player2?.Points);
						Assert.NotNull(payload.GameRounds);
						Assert.Equal(2, payload.GameRounds.Length);
						Assert.Equal(GameModus.Plakoto, payload.GameRounds[1].Modus);
						Assert.Equal(GamePhase.GameOver, payload.GameRounds[1].Phase);
						Assert.Equal(2, payload.GameRounds[1].Points);
						Assert.Equal(1, payload.GameRounds[1].GameRoundIndex);
						Assert.Equal(player1.PlayerId, payload.GameRounds[1].Winner);
						Assert.Equal(payload.Player1?.Id, payload.GameRounds[1].Winner);
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.DoesNotContain(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
				}
			});

			player2Connection.On<object>(ServerEventTypes.GameEndedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventMatchStatePayload payload)
				{
                    gameEvents.Enqueue((player2.PlayerId, payload));
					if (payload.GameRound == 1)
					{
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.Equal(2, payload.Player1?.Points);
						Assert.Equal(0, payload.Player2?.Points);
						Assert.NotNull(payload.GameRounds);
						Assert.Single(payload.GameRounds);
						Assert.Equal(GameModus.Portes, payload.GameRounds[0].Modus);
						Assert.Equal(GamePhase.GameOver, payload.GameRounds[0].Phase);
						Assert.Equal(2, payload.GameRounds[0].Points);
						Assert.Equal(0, payload.GameRounds[0].GameRoundIndex);
						Assert.Equal(player1.PlayerId, payload.GameRounds[0].Winner);
						Assert.Equal(payload.Player1?.Id, payload.GameRounds[0].Winner);
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.DoesNotContain(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
					else if (payload.GameRound == 2)
					{
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.Equal(4, payload.Player1?.Points);
						Assert.Equal(0, payload.Player2?.Points);
						Assert.NotNull(payload.GameRounds);
						Assert.Equal(2, payload.GameRounds.Length);
						Assert.Equal(GameModus.Plakoto, payload.GameRounds[1].Modus);
						Assert.Equal(GamePhase.GameOver, payload.GameRounds[1].Phase);
						Assert.Equal(2, payload.GameRounds[1].Points);
						Assert.Equal(1, payload.GameRounds[1].GameRoundIndex);
						Assert.Equal(player1.PlayerId, payload.GameRounds[1].Winner);
						Assert.Equal(payload.Player1?.Id, payload.GameRounds[1].Winner);
						Assert.Equal(2, payload.AllowedCommands.Length);
						Assert.Contains(ServerCommands.StartGameCommand, payload.AllowedCommands);
						Assert.DoesNotContain(ServerCommands.ResignGameCommand, payload.AllowedCommands);
						Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
					}
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
				}
			});

			var matchEndedForPlayer1 = false;
			player1Connection.On<object>(ServerEventTypes.MatchEndedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventMatchStatePayload payload)
				{
                    matchEvents.Enqueue((player1.PlayerId, payload));
                    polls.Enqueue(PollSummaryAsync(client, payload.AnalysisUrl!, token));
					Assert.Empty(payload.AllowedCommands);
					Assert.Equal(6, payload.Player1?.Points);
					Assert.Equal(0, payload.Player2?.Points);
					Assert.NotNull(payload.GameRounds);
					Assert.Equal(3, payload.GameRounds.Length);
					Assert.Equal(GameModus.Portes, payload.GameRounds[0].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[0].Phase);
					Assert.Equal(2, payload.GameRounds[0].Points);
					Assert.Equal(0, payload.GameRounds[0].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[0].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[0].Winner);
					Assert.Equal(GameModus.Plakoto, payload.GameRounds[1].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[1].Phase);
					Assert.Equal(2, payload.GameRounds[1].Points);
					Assert.Equal(1, payload.GameRounds[1].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[1].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[1].Winner);
					Assert.Equal(GameModus.Fevga, payload.GameRounds[2].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[2].Phase);
					Assert.Equal(2, payload.GameRounds[2].Points);
					Assert.Equal(2, payload.GameRounds[2].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[2].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[2].Winner);
					Assert.Empty(payload.AllowedCommands);
					matchEndedForPlayer1 = true;
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
				}
			});

			var matchEndedForPlayer2 = false;
			player2Connection.On<object>(ServerEventTypes.MatchEndedEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
				if (contract?.Payload is EventMatchStatePayload payload)
				{
                    matchEvents.Enqueue((player2.PlayerId, payload));
                    polls.Enqueue(PollSummaryAsync(client, payload.AnalysisUrl!, token));
					Assert.Empty(payload.AllowedCommands);
					Assert.Equal(6, payload.Player1?.Points);
					Assert.Equal(0, payload.Player2?.Points);
					Assert.NotNull(payload.GameRounds);
					Assert.Equal(3, payload.GameRounds.Length);
					Assert.Equal(GameModus.Portes, payload.GameRounds[0].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[0].Phase);
					Assert.Equal(2, payload.GameRounds[0].Points);
					Assert.Equal(0, payload.GameRounds[0].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[0].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[0].Winner);
					Assert.Equal(GameModus.Plakoto, payload.GameRounds[1].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[1].Phase);
					Assert.Equal(2, payload.GameRounds[1].Points);
					Assert.Equal(1, payload.GameRounds[1].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[1].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[1].Winner);
					Assert.Equal(GameModus.Fevga, payload.GameRounds[2].Modus);
					Assert.Equal(GamePhase.GameOver, payload.GameRounds[2].Phase);
					Assert.Equal(2, payload.GameRounds[2].Points);
					Assert.Equal(2, payload.GameRounds[2].GameRoundIndex);
					Assert.Equal(player1.PlayerId, payload.GameRounds[2].Winner);
					Assert.Equal(payload.Player1?.Id, payload.GameRounds[2].Winner);
					Assert.Empty(payload.AllowedCommands);
					matchEndedForPlayer2 = true;
				}
				else
				{
					Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
				}
			});

			// ##################################################
			// PLAYERS RECEIVE DISCONNECT EVENT
			// ##################################################

			var player1MustDisconnect = false;
			player1Connection.On<object>(ServerEventTypes.ForceDisconnectEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EmptyEventPayload>>(response.ToString() ?? "");
				if (contract?.Payload is EmptyEventPayload payload)
				{
					Assert.Empty(payload.AllowedCommands);
				}
				Assert.Equal(HubConnectionState.Connected, player1Connection.State);
				player1MustDisconnect = true;
			});

			var player2MustDisconnect = false;
			player2Connection.On<object>(ServerEventTypes.ForceDisconnectEvent, response =>
			{
				Assert.NotNull(response);
				var contract = JsonConvert.DeserializeObject<EventResponseContract<EmptyEventPayload>>(response.ToString() ?? "");
				if (contract?.Payload is EmptyEventPayload payload)
				{
					Assert.Empty(payload.AllowedCommands);
				}
				Assert.Equal(HubConnectionState.Connected, player2Connection.State);
				player2MustDisconnect = true;
			});

			await player1Connection.StartAsync(TestContext.Current.CancellationToken);
			await player2Connection.StartAsync(TestContext.Current.CancellationToken);

			// join the match
			await player1Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player1.PlayerId.ToString(), TestContext.Current.CancellationToken);
			await player2Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player2.PlayerId.ToString(), TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// start the match and first game
			await player1Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, TestContext.Current.CancellationToken);
			await player2Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// player 1 does not have to roll his dices on the first game

			// player 1 moves first checker and wins the first game
			await player1Connection.InvokeAsync(ServerCommands.MoveCommand, matchId, 23, BoardPositions.BearOffWhite, TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// start game round 2
			await player1Connection.InvokeAsync(ServerCommands.StartGameCommand, matchId, TestContext.Current.CancellationToken);
			await player2Connection.InvokeAsync(ServerCommands.StartGameCommand, matchId, TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// player 1 rolls the dice
			await player1Connection.InvokeAsync(ServerCommands.RollCommand, matchId, TestContext.Current.CancellationToken);

			await Task.Delay(1500, TestContext.Current.CancellationToken);

			// player 1 moves first checker and wins the second game
			await player1Connection.InvokeAsync(ServerCommands.MoveCommand, matchId, 23, BoardPositions.BearOffWhite, TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// start game round 3
			await player1Connection.InvokeAsync(ServerCommands.StartGameCommand, matchId, TestContext.Current.CancellationToken);
			await player2Connection.InvokeAsync(ServerCommands.StartGameCommand, matchId, TestContext.Current.CancellationToken);

			await Task.Delay(500, TestContext.Current.CancellationToken);

			// player 1 rolls the dice
			await player1Connection.InvokeAsync(ServerCommands.RollCommand, matchId, TestContext.Current.CancellationToken);

			await Task.Delay(1500, TestContext.Current.CancellationToken);

			// player 1 moves first checker and wins the third game
			await player1Connection.InvokeAsync(ServerCommands.MoveCommand, matchId, 23, BoardPositions.BearOffWhite, TestContext.Current.CancellationToken);

			// match ended
			await Task.Delay(500, TestContext.Current.CancellationToken);

			await TestHelper.WaitUntilAsync(() => matchEndedForPlayer1 && matchEndedForPlayer2, "match ended", errors);
			await TestHelper.WaitUntilAsync(() => player1MustDisconnect && player2MustDisconnect, "force disconnect", errors);
			Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors));

            await TestHelper.WaitUntilAsync(() => _analysisRequests.Count == 3, "analysis for all three games before polling", errors);
            var analysed = _analysisRequests.ToArray();
            Assert.Equal((GameModus.Portes, 0, 0, (int?)null), (analysed[0].Modus, analysed[0].WhitePoints, analysed[0].BlackPoints, analysed[0].MatchLength));
            Assert.Equal((GameModus.Plakoto, 2, 0, (int?)null), (analysed[1].Modus, analysed[1].WhitePoints, analysed[1].BlackPoints, analysed[1].MatchLength));
            Assert.Equal((GameModus.Fevga, 4, 0, (int?)null), (analysed[2].Modus, analysed[2].WhitePoints, analysed[2].BlackPoints, analysed[2].MatchLength));
            Assert.Equal(4, gameEvents.Count);
            Assert.All(gameEvents, entry =>
            {
                var gameId = analysed[entry.Payload.GameRound - 1].GameId;
                Assert.Equal($"api/analysis/matches/{matchId}/games/{gameId}/summary?waitForHistory=true&playerId={entry.PlayerId}", entry.Payload.AnalysisUrl);
                Assert.Null(entry.Payload.RatingUrl);
            });
            Assert.Equal(2, matchEvents.Count);
            Assert.All(matchEvents, entry =>
            {
                Assert.Equal($"api/analysis/matches/{matchId}/summary?waitForHistory=true&playerId={entry.PlayerId}", entry.Payload.AnalysisUrl);
                var ratingUrl = modus == MatchModus.Ranked ? $"players/{entry.PlayerId}/rating/Tavli/CashGame?matchId={matchId}" : null;
                Assert.Equal(ratingUrl, entry.Payload.RatingUrl);
            });
            var replies = await Task.WhenAll(polls);
            Assert.Equal(2, replies.Length);
            foreach (var (view, latency) in replies)
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"Match event to 200 in {latency.TotalMilliseconds:F1} ms");
                Assert.Equal((6, 0), (view.White.Points, view.Black.Points));
                Assert.Equal(analysed.Select(game => game.GameId), view.Games.Select(game => game.GameId));
                Assert.All(view.Games, game => Assert.Empty(game.Decisions));
            }

            var firstGameEvent = gameEvents.First();
            using var gameSummaryResponse = await client.GetAsync($"/game/{firstGameEvent.Payload.AnalysisUrl}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, gameSummaryResponse.StatusCode);

			// Let the winning move invocation complete before closing its transport.
			await player1Connection.StopAsync(TestContext.Current.CancellationToken);
			await player2Connection.StopAsync(TestContext.Current.CancellationToken);

			Assert.Equal(HubConnectionState.Disconnected, player1Connection.State);
			Assert.Equal(HubConnectionState.Disconnected, player2Connection.State);

			await player1Connection.DisposeAsync();
			await player2Connection.DisposeAsync();
			client.Dispose();
		}

        private static async Task<(MatchAnalysisViewPayload View, TimeSpan Latency)> PollSummaryAsync(
            HttpClient client, string route, CancellationToken token)
        {
            var started = Stopwatch.GetTimestamp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (true)
            {
                using var response = await client.GetAsync($"/game/{route}", timeout.Token);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    await Task.Delay(response.Headers.RetryAfter!.Delta!.Value, timeout.Token);
                    continue;
                }

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var elapsed = Stopwatch.GetElapsedTime(started);
                var json = await response.Content.ReadAsStringAsync(timeout.Token);
                var result = JsonConvert.DeserializeObject<ResponseContract<MatchAnalysisViewPayload>>(json);
                return (result!.Payload, elapsed);
            }
        }

        private GameAnalysisPayload AnalyzeGame(AnalyzeGameRequestContract request)
        {
            var parser = new MATParser();
            var history = parser.ParseGame(parser.DecodeBinary(Convert.FromBase64String(request.History)));
            _analysisRequests.Enqueue((history.Id, history.Modus, request.WhitePoints, request.BlackPoints, request.MatchLength));
            return new GameAnalysisPayload
            {
                GameId = history.Id,
                Modus = history.Modus,
                White = new PlayerAnalysisSummaryContract { PlayerId = history.Player1Id, Points = history.Points },
                Black = new PlayerAnalysisSummaryContract { PlayerId = history.Player2Id, Points = 0 },
                Decisions = [new DecisionAnalysisContract { IsWhite = true }],
            };
        }
	}
}
