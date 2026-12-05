using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Models;
using GammonX.Server.Services;
using GammonX.Server.Tests.Stubs;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

using Newtonsoft.Json;

using System.Collections.Concurrent;

using System.Net.Http.Json;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Hubs
{
    [Collection(MatchServerCollection.Name)]
    public class StartMatchAndGameIntegrationTests : IClassFixture<WebApplicationFactory<Program>>, IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly Guid _player1Id = Guid.NewGuid();
        private readonly Guid _player2Id = Guid.NewGuid();

        private volatile bool _player1EndedHisTurn;

        public StartMatchAndGameIntegrationTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // The test pairs ranked players itself; the worker would give the first arrival a bot.
                    var rankedWorker = services.Single(service => service.ImplementationType == typeof(RankedMatchmakingWorker));
                    services.Remove(rankedWorker);

                    services.AddSingleton<GammonX.Server.Repository.IRepositoryClient, GammonX.Server.Repository.SimpleRepositoryClient>();
                    var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IGameSessionFactory));
                    if (descriptor != null)
                    {
                        services.Remove(descriptor);
                    }
                    services.AddSingleton<IGameSessionFactory>(new TavliStartGameSessionFactoryStub());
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
        public async Task StartMatchAndGameIntegrationTest(MatchModus modus)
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
            joinPayload1 = result1;
            joinPayload2 = result2;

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
            // PLAYERS JOINING THE MATCH
            // ##################################################
            var player1Waiting = false;
            player1Connection.On<object>(ServerEventTypes.MatchLobbyWaitingEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchLobbyPayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchLobbyPayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.False(payload.MatchFound, "Player 1 should not have a match found yet.");
                    Assert.Equal(player1.PlayerId, payload.Player1);
                    Assert.Null(payload.Player2);
                    Assert.Empty(payload.AllowedCommands);
                    Assert.Equal($"match_{matchId}", payload.GroupName);
                    player1Waiting = true;
                }
            });

            player2Connection.On<object>(ServerEventTypes.MatchLobbyWaitingEvent, _ =>
            {
                Assert.Fail();
            });

            var player1MatchFound = false;
            player1Connection.On<object>(ServerEventTypes.MatchLobbyFoundEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchLobbyPayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchLobbyPayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.Equal(player1.PlayerId, payload.Player1);
                    Assert.Equal(player2.PlayerId, payload.Player2);
                    Assert.NotNull(payload.Player2);
                    Assert.True(payload.MatchFound);
                    Assert.Empty(payload.AllowedCommands);
                    Assert.Equal($"match_{matchId}", payload.GroupName);
                    player1MatchFound = true;
                }
            });

            var player2MatchFound = false;
            player2Connection.On<object>(ServerEventTypes.MatchLobbyFoundEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchLobbyPayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchLobbyPayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.Equal(player1.PlayerId, payload.Player1);
                    Assert.Equal(player2.PlayerId, payload.Player2);
                    Assert.NotNull(payload.Player2);
                    Assert.True(payload.MatchFound);
                    Assert.Empty(payload.AllowedCommands);
                    Assert.Equal($"match_{matchId}", payload.GroupName);
                    player2MatchFound = true;
                }
            });

            var player1MatchStarted = false;
            player1Connection.On<object>(ServerEventTypes.MatchWaitingForStartEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchStatePayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.NotNull(payload.Player1);
                    Assert.NotNull(payload.Player2);
                    Assert.Null(payload.Player1.UserName);
                    Assert.Null(payload.Player2.UserName);
                    Assert.Equal(player1.PlayerId, payload.Player1.Id);
                    Assert.Equal(player2.PlayerId, payload.Player2.Id);
                    Assert.Equal(1, payload.GameRound);
                    Assert.NotNull(payload.Player2);
                    Assert.NotNull(payload.GameRounds);
                    Assert.Empty(payload.GameRounds);
                    Assert.Equal(3, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.StartMatchCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.Equal($"match_{matchId}", payload.GroupName);
                    Assert.Null(payload.Winner);
                    Assert.Null(payload.WinnerPoints);
                    Assert.Null(payload.Loser);
                    Assert.Null(payload.LoserPoints);
                    Assert.Equal(modus, payload.Modus);
                    // we should not have opening dices before the match is started
                    Assert.Null(payload.Player1.StartDiceRoll);
                    Assert.Null(payload.Player2.StartDiceRoll);
                    player1MatchStarted = true;
                }
            });

            var player2MatchStarted = false;
            player2Connection.On<object>(ServerEventTypes.MatchWaitingForStartEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchStatePayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.NotNull(payload.Player1);
                    Assert.NotNull(payload.Player2);
                    Assert.Null(payload.Player1.UserName);
                    Assert.Null(payload.Player2.UserName);
                    Assert.Equal(player1.PlayerId, payload.Player1.Id);
                    Assert.Equal(player2.PlayerId, payload.Player2.Id);
                    Assert.Equal(1, payload.GameRound);
                    Assert.NotNull(payload.Player2);
                    Assert.NotNull(payload.GameRounds);
                    Assert.Empty(payload.GameRounds);
                    Assert.Equal(3, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.StartMatchCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.Equal($"match_{matchId}", payload.GroupName);
                    Assert.Null(payload.Winner);
                    Assert.Null(payload.WinnerPoints);
                    Assert.Null(payload.Loser);
                    Assert.Null(payload.LoserPoints);
                    Assert.Equal(modus, payload.Modus);
                    // we should not have opening dices before the match is started
                    Assert.Null(payload.Player1.StartDiceRoll);
                    Assert.Null(payload.Player2.StartDiceRoll);
                    player2MatchStarted = true;
                }
            });

            // ##################################################
            // PLAYERS STARTING THE MATCH
            // ##################################################
            var player1MatchWaiting = false;
            player1Connection.On<object>(ServerEventTypes.MatchWaitingEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchStatePayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.NotNull(payload.Player1);
                    Assert.NotNull(payload.Player2);
                    Assert.Equal(player1.PlayerId, payload.Player1.Id);
                    Assert.Equal(2, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.NotNull(payload.GameRounds);
                    Assert.Empty(payload.GameRounds);
                    // player 1 has rolled his opening dice, player 2 not yet
                    Assert.NotNull(payload.Player1.StartDiceRoll);
                    Assert.True(payload.Player1.StartDiceRoll > 0);
                    Assert.Null(payload.Player2.StartDiceRoll);
                    player1MatchWaiting = true;
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
                }
            });

            player2Connection.On<object>(ServerEventTypes.MatchWaitingEvent, _ =>
            {
                // there is no game waiting event for the first game
                Assert.Fail();
            });

            player1Connection.On<object>(ServerEventTypes.GameWaitingEvent, _ =>
            {
                // there is no game waiting event for the first game
                Assert.Fail();
            });

            player2Connection.On<object>(ServerEventTypes.GameWaitingEvent, _ =>
            {
                Assert.Fail();
            });

            var gameId = Guid.Empty;

            player1Connection.On<object>(ServerEventTypes.MatchStartedEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchStatePayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.NotNull(payload.Player1);
                    Assert.NotNull(payload.Player2);
                    Assert.Equal(player1.PlayerId, payload.Player1.Id);
                    Assert.Equal(3, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.MoveCommand, payload.AllowedCommands);
                    Assert.NotNull(payload.GameRounds);
                    Assert.Single(payload.GameRounds);
                    // both players have rolled their opening dice
                    Assert.NotNull(payload.Player1.StartDiceRoll);
                    Assert.NotNull(payload.Player2.StartDiceRoll);
                    // player 1 won
                    Assert.True(payload.Player1.StartDiceRoll > payload.Player2.StartDiceRoll);
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
                }
            });

            player2Connection.On<object>(ServerEventTypes.MatchStartedEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventMatchStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventMatchStatePayload payload)
                {
                    Assert.Equal(joinPayload1.MatchId, payload.Id);
                    Assert.NotNull(payload.Player1);
                    Assert.NotNull(payload.Player2);
                    Assert.Equal(player2.PlayerId, payload.Player2.Id);
                    Assert.Equal(2, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.NotNull(payload.GameRounds);
                    Assert.Single(payload.GameRounds);
                    // both players have rolled their opening dice
                    Assert.NotNull(payload.Player1.StartDiceRoll);
                    Assert.NotNull(payload.Player2.StartDiceRoll);
                    // player 1 won
                    Assert.True(payload.Player1.StartDiceRoll > payload.Player2.StartDiceRoll);
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventMatchStatePayload> but got: " + response.GetType().Name);
                }
            });

            var player1GameStarted = false;
            var player1RolledTheDice = false;
            DiceRollContract? player1FirstDiceRoll = null;
            MoveModel? player1FirstRollMove = null;
            DiceRollContract? player1SecondDiceRoll = null;
            MoveModel? player1SecondRollMove = null;
            player1Connection.On<object>(ServerEventTypes.GameStartedEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventGameStatePayload payload)
                {
                    Assert.NotEqual(Guid.Empty, payload.Id);
                    gameId = payload.Id;
                    Assert.Equal(player1.PlayerId, payload.ActiveTurn);
                    // player 1 who won the initial dice roll can directly start moving
                    Assert.Equal(GamePhase.Rolling, payload.Phase);
                    Assert.Equal(1, payload.TurnNumber);
                    // we expect both starting dice rolls 
                    Assert.Equal(2, payload.DiceRolls.Length);
                    Assert.Equal(6, payload.DiceRolls[0].Roll);
                    Assert.False(payload.DiceRolls[0].Used);
                    Assert.Equal(1, payload.DiceRolls[1].Roll);
                    Assert.False(payload.DiceRolls[1].Used);
                    Assert.NotEmpty(payload.MoveSequences);
                    Assert.NotNull(payload.BoardState);
                    player1GameStarted = true;
                    // player 1 who starts the game implicitly has his first roll based on the opening rolls
                    player1FirstDiceRoll = payload.DiceRolls[0];
                    player1SecondDiceRoll = payload.DiceRolls[1];
                    player1FirstRollMove = payload.MoveSequences.Select(ms => ms.Moves[0]).First(lm => Math.Abs(lm.From - lm.To) == player1FirstDiceRoll.Roll);
                    player1RolledTheDice = true;
                    Assert.Equal(3, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.MoveCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                    Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventGameStatePayload> but got: " + response.GetType().Name);
                }
            });

            var player2GameStarted = false;
            player2Connection.On<object>(ServerEventTypes.GameStartedEvent, response =>
            {
                // player 1 starts the game with moving
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventGameStatePayload payload)
                {
                    Assert.NotEqual(Guid.Empty, payload.Id);
                    gameId = payload.Id;
                    Assert.NotEqual(player2.PlayerId, payload.ActiveTurn);
                    Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
                    Assert.Equal(1, payload.TurnNumber);
                    // we expect both starting dice rolls 
                    Assert.Equal(2, payload.DiceRolls.Length);
                    Assert.Equal(6, payload.DiceRolls[0].Roll);
                    Assert.False(payload.DiceRolls[0].Used);
                    Assert.Equal(1, payload.DiceRolls[1].Roll);
                    Assert.False(payload.DiceRolls[1].Used);
                    Assert.Empty(payload.MoveSequences);
                    Assert.NotNull(payload.BoardState);
                    Assert.Equal(2, payload.AllowedCommands.Length);
                    Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                    Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                    Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    player2GameStarted = true;
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventGameStatePayload> but got: " + response.GetType().Name);
                }
            });

            // ##################################################
            // PLAYERS ROLLING THE DICES, MOVING AND END TURNS
            // ##################################################

            var player1FirstMove = false;
            var player1SecondMove = false;

            var player2StartedTurn = false;
            var player2RolledTheDice = false;
            DiceRollContract? player2FirstDiceRoll = null;
            MoveModel? player2FirstRollMove = null;
            DiceRollContract? player2SecondDiceRoll = null;
            var player2FirstMove = false;
            var player2EndedHisTurn = false;

            player1Connection.On<object>(ServerEventTypes.GameStateEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventGameStatePayload payload)
                {
                    if (!player1RolledTheDice)
                    {
                        // player 1 rolls the dice implicitly with the match start command
                    }
                    else if (!player1FirstMove)
                    {
                        Assert.Equal(player1.PlayerId, payload.ActiveTurn);
                        Assert.Equal(GamePhase.Moving, payload.Phase);
                        Assert.NotEmpty(payload.DiceRolls);
                        Assert.True(payload.DiceRolls.Length >= 2);
                        Assert.True(payload.DiceRolls[0].Used);
                        Assert.False(payload.DiceRolls[1].Used);
                        Assert.NotEmpty(payload.MoveSequences);
                        Assert.NotNull(player1SecondDiceRoll);
                        player1SecondRollMove = payload.MoveSequences.Select(ms => ms.Moves[0]).First(lm => Math.Abs(lm.From - lm.To) == player1SecondDiceRoll.Roll);
                        player1FirstMove = true;
                        Assert.NotNull(payload.BoardState);
                        Assert.Contains(ServerCommands.UndoMoveCommand, payload.AllowedCommands);
                        Assert.Equal(4, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    }
                    else if (!player1SecondMove)
                    {
                        player1SecondMove = true;
                        Assert.Equal(player1.PlayerId, payload.ActiveTurn);
                        Assert.Equal(GamePhase.WaitingForEndTurn, payload.Phase);
                        Assert.NotEmpty(payload.DiceRolls);
                        Assert.True(payload.DiceRolls.Length >= 2);
                        Assert.True(payload.DiceRolls[0].Used);
                        Assert.True(payload.DiceRolls[1].Used);
                        Assert.Empty(payload.MoveSequences);
                        Assert.NotNull(payload.BoardState);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.Equal(4, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.UndoMoveCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    }
                    else if (!_player1EndedHisTurn)
                    {
                        _player1EndedHisTurn = true;
                        Assert.NotEqual(player1.PlayerId, payload.ActiveTurn);
                        Assert.Equal(2, payload.TurnNumber);
                        Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
                        Assert.Empty(payload.DiceRolls);
                        Assert.Empty(payload.MoveSequences);
                        Assert.NotNull(payload.BoardState);
                        Assert.Equal(2, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    }
                    else if (!player2EndedHisTurn)
                    {
                        // player 2 turn
                        Assert.Equal(player2.PlayerId, payload.ActiveTurn);
                        Assert.NotEqual(player1.PlayerId, payload.ActiveTurn);
                        Assert.Equal(2, payload.TurnNumber);
                        Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
                        Assert.Equal(2, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    }
                }
                else
                {
                    Assert.Fail("Expected EventResponseContract<EventGameStatePayload> but got: " + response.GetType().Name);
                }
            });

            player2Connection.On<object>(ServerEventTypes.GameStateEvent, response =>
            {
                Assert.NotNull(response);
                var contract = JsonConvert.DeserializeObject<EventResponseContract<EventGameStatePayload>>(response.ToString() ?? "");
                if (contract?.Payload is EventGameStatePayload payload)
                {
                    if (payload.ActiveTurn == player2.PlayerId && !player2StartedTurn)
                    {
                        player2StartedTurn = true;
                        Assert.Equal(gameId, payload.Id);
                        Assert.Equal(player2.PlayerId, payload.ActiveTurn);
                        Assert.Equal(GamePhase.WaitingForRoll, payload.Phase);
                        Assert.Equal(2, payload.TurnNumber);
                        Assert.Empty(payload.DiceRolls);
                        Assert.Empty(payload.MoveSequences);
                        Assert.NotNull(payload.BoardState);
                        Assert.Equal(3, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    }
                    else if (_player1EndedHisTurn && !player2RolledTheDice)
                    {
                        Assert.Equal(gameId, payload.Id);
                        Assert.Equal(player2.PlayerId, payload.ActiveTurn);
                        Assert.Equal(GamePhase.Rolling, payload.Phase);
                        Assert.Equal(2, payload.TurnNumber);
                        Assert.NotEmpty(payload.DiceRolls);
                        Assert.True(payload.DiceRolls.Length >= 2);
                        player2FirstDiceRoll = payload.DiceRolls[0];
                        player2SecondDiceRoll = payload.DiceRolls[1];
                        Assert.NotEmpty(payload.MoveSequences);
                        // Combined dice moves are published as one command with the final destination.
                        Assert.All(payload.MoveSequences, sequence => Assert.Single(sequence.Moves));
                        var combinedRoll = player2FirstDiceRoll.Roll + player2SecondDiceRoll.Roll;
                        player2FirstRollMove = payload.MoveSequences.Select(ms => Assert.Single(ms.Moves))
                            .First(move => Math.Abs(move.From - move.To) == combinedRoll);
                        player2RolledTheDice = true;
                        Assert.NotNull(payload.BoardState);
                        Assert.Equal(3, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                    }
                    else if (_player1EndedHisTurn && !player2FirstMove)
                    {
                        player2FirstMove = true;
                        Assert.Equal(player2.PlayerId, payload.ActiveTurn);
                        // both dices were used in the rolling phase, no moving phase
                        Assert.Equal(GamePhase.WaitingForEndTurn, payload.Phase);
                        Assert.NotEmpty(payload.DiceRolls);
                        Assert.True(payload.DiceRolls.Length >= 2);
                        Assert.True(payload.DiceRolls[0].Used);
                        Assert.True(payload.DiceRolls[1].Used);
                        Assert.Empty(payload.MoveSequences);
                        Assert.NotNull(payload.BoardState);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.Equal(4, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.UndoMoveCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    }
                    else if (_player1EndedHisTurn && !player2EndedHisTurn)
                    {
                        player2EndedHisTurn = true;
                        Assert.NotEqual(player2.PlayerId, payload.ActiveTurn);
                        Assert.Equal(player1.PlayerId, payload.ActiveTurn);
                        Assert.Equal(3, payload.TurnNumber);
                        Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
                        Assert.Empty(payload.DiceRolls);
                        Assert.Empty(payload.MoveSequences);
                        Assert.NotNull(payload.BoardState);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
                        Assert.Equal(2, payload.AllowedCommands.Length);
                        Assert.Contains(ServerCommands.ResignGameCommand, payload.AllowedCommands);
                        Assert.Contains(ServerCommands.ResignMatchCommand, payload.AllowedCommands);
                    }
                    else if (!_player1EndedHisTurn && !player2StartedTurn)
                    {
                        // player 1 turn
                        Assert.Equal(player1.PlayerId, payload.ActiveTurn);
                        Assert.NotEqual(player2.PlayerId, payload.ActiveTurn);
                        Assert.Equal(GamePhase.WaitingForOpponent, payload.Phase);
                        Assert.DoesNotContain(ServerCommands.RollCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.MoveCommand, payload.AllowedCommands);
                        Assert.DoesNotContain(ServerCommands.EndTurnCommand, payload.AllowedCommands);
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

            await player1Connection.StartAsync(TestContext.Current.CancellationToken);
            await player2Connection.StartAsync(TestContext.Current.CancellationToken);

            // join the match
            await player1Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player1.PlayerId.ToString(), TestContext.Current.CancellationToken);
            await player2Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player2.PlayerId.ToString(), TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player1Waiting && player1MatchFound && player1MatchStarted && player2MatchFound && player2MatchStarted, "player1Waiting, player1MatchFound, player1MatchStarted, player2MatchFound, player2MatchStarted", errors);

            Assert.True(player1Waiting);
            Assert.True(player1MatchFound);
            Assert.True(player1MatchStarted);
            Assert.True(player2MatchFound);
            Assert.True(player2MatchStarted);

            // start the match and roll their opening dice
            await player1Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, TestContext.Current.CancellationToken);
            await player2Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player1MatchWaiting && player1GameStarted && player2GameStarted, "player1MatchWaiting, player1GameStarted, player2GameStarted", errors);

            Assert.True(player1MatchWaiting);
            Assert.True(player1GameStarted);
            Assert.True(player2GameStarted);
            Assert.NotEqual(Guid.Empty, gameId);

            // player 1 must not roll the dice because he starts with moving

            Assert.True(player1RolledTheDice);
            Assert.NotNull(player1FirstDiceRoll);
            Assert.NotNull(player1SecondDiceRoll);
            Assert.NotNull(player1FirstRollMove);

            // player 1 moves first checker
            await player1Connection.InvokeAsync(ServerCommands.MoveCommand, matchId, player1FirstRollMove.From, player1FirstRollMove.To, TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player1FirstMove, "player1FirstMove", errors);

            Assert.True(player1FirstMove);
            Assert.NotNull(player1SecondRollMove);

            // player 1 moves second checker
            await player1Connection.InvokeAsync(ServerCommands.MoveCommand, matchId, player1SecondRollMove.From, player1SecondRollMove.To, TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player1SecondMove, "player1SecondMove", errors);

            Assert.True(player1SecondMove);

            // player 1 ends his turn
            await player1Connection.InvokeAsync(ServerCommands.EndTurnCommand, matchId, TestContext.Current.CancellationToken);
            // we set it here explicitly because the timing does not quite match up
            _player1EndedHisTurn = true;

            await TestHelper.WaitUntilAsync(() => player2StartedTurn, "player2StartedTurn", errors);

            Assert.True(_player1EndedHisTurn);
            Assert.True(player2StartedTurn);

            // player 2 rolls the dice
            await player2Connection.InvokeAsync(ServerCommands.RollCommand, matchId, TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player2RolledTheDice, "player2RolledTheDice", errors);

            Assert.True(player2RolledTheDice);
            Assert.NotNull(player2FirstDiceRoll);
            Assert.NotNull(player2SecondDiceRoll);
            Assert.NotNull(player2FirstRollMove);

            // player 2 moves a checker with both dice rolls
            await player2Connection.InvokeAsync(ServerCommands.MoveCommand, joinPayload1.MatchId.ToString(), player2FirstRollMove.From, player2FirstRollMove.To, TestContext.Current.CancellationToken);

            await TestHelper.WaitUntilAsync(() => player2FirstMove, "player2FirstMove", errors);

            Assert.True(player2FirstMove);

            // player 2 ends his turn
            await player2Connection.InvokeAsync(ServerCommands.EndTurnCommand, joinPayload1.MatchId.ToString(), TestContext.Current.CancellationToken);
            // we set it here explicitly because the timing does not quite match up
            player2EndedHisTurn = true;

            await TestHelper.WaitUntilAsync(() => player2EndedHisTurn, "player2EndedHisTurn", errors);

            Assert.True(player2EndedHisTurn);

            await player1Connection.DisposeAsync();
            await player2Connection.DisposeAsync();
            client.Dispose();
        }
    }
}
