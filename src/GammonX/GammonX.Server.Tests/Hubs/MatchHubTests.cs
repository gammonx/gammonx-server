using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Contracts;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Queue;
using GammonX.Server.Repository;
using GammonX.Server.Services;
using GammonX.Server.Tests.Testdata;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Moq;

using System.Security.Claims;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Hubs
{
    public class MatchHubTests
    {
        private readonly HttpClient _wildBgClient = new() { BaseAddress = new Uri("http://localhost:8082/bot/wildbg/") };
        private readonly MarsClient _marsClient = new(null, null) { BaseAddress = new Uri("http://localhost:8083/bot/mars/") };
        private readonly LocalMatchSessionRepository _matchRepo;
        private readonly LocalPlayerConnectionRepository _playerConnRepo;
        private readonly IDiceServiceFactory _diceFactory;
        private readonly IBotService _wildBgBot;
        private readonly IBotService _marsBot;
        private readonly MatchLobbyHub _hub;
        private readonly LocalNormalMatchmakingService _normalService;
        private readonly LocalRankedMatchmakingService _rankedService;
        private readonly LocalBotMatchmakingService _botMatchService;
        private readonly Guid _player1Id = Guid.NewGuid();
        private readonly Guid _player2Id = Guid.NewGuid();
        private readonly Mock<IWorkQueueService> _workQueueService;
        private readonly ICancellationTokenService _cancellationTokenService;
        private readonly BotTurnRecoveryService _botRecovery;
        private readonly DeadlineTestClock _deadlineClock = new();
        private readonly Dictionary<Guid, IMatchSessionModel> _completedMatches = new();


        public MatchHubTests()
        {
            _playerConnRepo = new LocalPlayerConnectionRepository();
            _diceFactory = new DiceServiceFactory();
            var gameSessionFactory = new GameSessionFactory(_diceFactory);
            var matchSessionFactory = new MatchSessionFactory(gameSessionFactory);
            _matchRepo = new LocalMatchSessionRepository(matchSessionFactory);
            _normalService = new LocalNormalMatchmakingService(_playerConnRepo);

            var mockScopeFactory = new Mock<IServiceScopeFactory>();
            Assert.NotNull(mockScopeFactory);

            _workQueueService = new();
            _workQueueService.Setup(x => x.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _workQueueService.Setup(x => x.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<MatchRecordContracts, CancellationToken>((records, _) => _completedMatches[records.Player1.Id] = _matchRepo.Get(records.Player1.Id)!)
                .Returns(Task.CompletedTask);
            _workQueueService.Setup(x => x.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _workQueueService.Setup(x => x.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            var stubRepoClient = new SimpleRepositoryClient();

            _rankedService = new LocalRankedMatchmakingService(_playerConnRepo, stubRepoClient) { BotFallbackGrace = TimeSpan.Zero };
            _botMatchService = new LocalBotMatchmakingService(_playerConnRepo);
            var compositeService = new LocalCompositeMatchmakingService(_playerConnRepo);
            compositeService.AddService(MatchModus.Normal, _normalService);
            compositeService.AddService(MatchModus.Ranked, _rankedService);
            compositeService.AddService(MatchModus.Bot, _botMatchService);
            _wildBgBot = new WildbgBotService(_wildBgClient);
            _marsBot = new MarsBotService(_marsClient);
            _cancellationTokenService = new LocalCancelTokenService();
            _botRecovery = new BotTurnRecoveryService(_cancellationTokenService, _deadlineClock);
            _hub = new MatchLobbyHub(BuildServiceProvider(compositeService));
        }

        [Theory]
        [InlineData(MatchModus.Bot, false)]
        [InlineData(MatchModus.Bot, true)]
        [InlineData(MatchModus.Ranked, false)]
        [InlineData(MatchModus.Ranked, true)]
        public async Task BotLobbyStartsAndPublishesRatingsOnlyWhenRanked(MatchModus modus, bool botStarts)
        {
            // Arrange.
            var fixture = await CreateBotLobbyFixture(modus, botStarts);
            var id = fixture.Session.Id;

            // Act.
            await fixture.Hub.StartMatchAsync(id.ToString());

            // Assert.
            var started = _matchRepo.Get(id)!;
            Assert.True(started.Player2.IsBot);
            Assert.Equal(WellKnownBotPlayers.GetBotPlayerId(BotLevel.Hard), started.Player2.Id);
            Assert.Equal(modus, started.Modus);
            Assert.Equal(BotLevel.Hard, started.BotLevel);
            Assert.NotNull(started.StartedAt);
            Assert.Equal(started.Player1.Id, started.GetGameSession(started.GameRound)!.ActivePlayer);
            Assert.False(started.Player1.IsBot);
            fixture.Clients.Verify(value => value.Client(started.Player1.ConnectionId), Times.AtLeastOnce);
            fixture.Clients.Verify(value => value.Client(WellKnownBotPlayers.ConnectionId), Times.Never);

            var matchmaking = GetService(modus);
            Assert.Equal(id, await matchmaking.FindParticipantMatchAsync(started.Player1.Id, fixture.QueueId, TestContext.Current.CancellationToken));
            await fixture.Hub.ResignMatchAsync(id.ToString());
            Assert.Null(_matchRepo.Get(id));
            Assert.Null(await matchmaking.FindParticipantMatchAsync(started.Player1.Id, fixture.QueueId, TestContext.Current.CancellationToken));
            var next = await matchmaking.JoinQueueAsync(started.Player1.Id, new QueueKey(MatchVariant.Backgammon, modus, MatchType.SevenPointGame, BotLevel.Hard), TestContext.Current.CancellationToken);
            Assert.NotEqual(fixture.QueueId, next.Id);
            _workQueueService.Verify(value => value.EnqueueRatingProcessingAsync(
                It.Is<MatchRecordContracts>(records => records.Player1.Id == id && records.Player2.PlayerId == started.Player2.Id),
                It.IsAny<CancellationToken>()), modus == MatchModus.Ranked ? Times.Once() : Times.Never());
            Assert.NotNull(_playerConnRepo.Get(started.Player2.Id));
        }

        [Fact]
        public async Task StartNotificationFailureLeavesStartedMatchWithoutLobby()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var id = fixture.Session.Id;
            var client = Mock.Get(fixture.Clients.Object.Client(fixture.Session.Player1.ConnectionId));
            var started = CaptureStoredSessions(client, id, ServerEventTypes.MatchStartedEvent, failSend: true);

            // Act
            await fixture.Hub.StartMatchAsync(id.ToString());

            // Assert
            Assert.NotNull(Assert.Single(started).StartedAt);
            Assert.False(_matchRepo.Get(id)!.IsMatchOver());
            Assert.False(_rankedService.TryFindMatchLobby(id, out _));
            Assert.False(_rankedService.TryFindMatchLobby(fixture.QueueId, out _));
        }

        [Fact]
        public async Task OpeningBotEvaluationFailsAfterLobbyRemoval()
        {
            // Arrange
            var bot = new Mock<IBotService>();
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked, botStarts: true, botService: bot.Object);
            var id = fixture.Session.Id;
            bool? lobbyPresent = null;
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => lobbyPresent = _rankedService.TryFindMatchLobby(id, out _) ||
                    _rankedService.TryFindMatchLobby(fixture.QueueId, out _))
                .ThrowsAsync(new InvalidOperationException("Bot evaluation failed."));

            // Act
            await fixture.Hub.StartMatchAsync(id.ToString());

            // Assert
            Assert.False(lobbyPresent);
            var match = _matchRepo.Get(id)!;
            Assert.NotNull(match.StartedAt);
            Assert.Equal(match.Player1.Id, match.GetGameSession(match.GameRound)!.ActivePlayer);
        }

        [Fact]
        public async Task RankedBotCleanupPreservesOtherMatchUsingSameBot()
        {
            // Arrange.
            var first = await CreateBotLobbyFixture(MatchModus.Ranked);
            var second = await CreateBotLobbyFixture(MatchModus.Ranked);
            await first.Hub.StartMatchAsync(first.Session.Id.ToString());
            await second.Hub.StartMatchAsync(second.Session.Id.ToString());
            var botConnection = _playerConnRepo.Get(first.Session.Player2.Id);

            // Act.
            await first.Hub.ResignMatchAsync(first.Session.Id.ToString());

            // Assert.
            Assert.Same(botConnection, _playerConnRepo.Get(second.Session.Player2.Id));
            var surviving = _matchRepo.Get(second.Session.Id)!;
            Assert.False(surviving.IsMatchOver());
            Assert.Equal(0, surviving.Player2.Points);
            await second.Hub.ResignMatchAsync(second.Session.Id.ToString());
            Assert.Null(_matchRepo.Get(second.Session.Id));
            Assert.Same(botConnection, _playerConnRepo.Get(second.Session.Player2.Id));
        }

        [Fact]
        public async Task RankedBotReconnectResumesInterruptedTurn()
        {
            // Arrange: the original connection cancels a request after one move commits.
            using var connection = new CancellationTokenSource();
            var bot = new Mock<IBotService>();
            var requests = 0;
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((IMatchSessionModel match, Guid _, CancellationToken token) =>
                {
                    var moves = match.GetGameSession(match.GameRound)!.GetLegalMoveSequences(false).First().Moves;
                    if (++requests == 2)
                    {
                        connection.Cancel();
                        Assert.True(token.IsCancellationRequested);
                    }

                    return Task.FromResult(new MoveSequenceModel { Moves = [moves[0]] });
                });
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked, botService: bot.Object);
            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());
            var session = fixture.Session;
            var connectionId = session.Player1.ConnectionId;
            fixture.Hub.Context = new HubCallerContextStub(connectionId, session.Player1.Id, session.Id, connection.Token);
            await using (var setupLease = await _matchRepo.AcquireStateAsync(session.Id, TestContext.Current.CancellationToken))
            {
                var working = setupLease.Get()!;
                var game = working.GetGameSession(working.GameRound)!;
                foreach (var move in game.GetLegalMoveSequences(true).First().Moves.ToArray())
                {
                    working.MoveCheckers(working.Player1.Id, move.From, move.To);
                }
                var dice = new Mock<IDiceService>();
                dice.Setup(service => service.Roll(2, 6)).Returns([2, 1]);
                game.InjectDiceServiceMock(dice.Object);
                Assert.True(setupLease.Commit());
            }

            // Act
            await fixture.Hub.EndTurnAsync(session.Id.ToString());
            var interrupted = _matchRepo.Get(session.Id)!;
            var interruptedGame = interrupted.GetGameSession(interrupted.GameRound)!;
            Assert.Equal(2, requests);
            Assert.Equal(session.Player2.Id, interruptedGame.ActivePlayer);
            Assert.Single(interruptedGame.DiceRolls, roll => roll.Used);
            Assert.False(_cancellationTokenService.TryGet(BotRecoveryKey(session), out _));
            var remaining = interruptedGame.GetLegalMoveSequences(false).First().Moves[0];
            interrupted.MoveCheckers(session.Player2.Id, remaining.From, remaining.To);
            interrupted.EndTurn(session.Player2.Id);

            await fixture.Hub.OnDisconnectedAsync(null);
            fixture.Hub.Context = new HubCallerContextStub("reconnected-human", session.Player1.Id, session.Id);
            await fixture.Hub.OnConnectedAsync();

            // Assert
            var resumed = _matchRepo.Get(session.Id)!;
            var resumedGame = resumed.GetGameSession(resumed.GameRound)!;
            Assert.Equal(3, requests);
            Assert.Equal("reconnected-human", resumed.Player1.ConnectionId);
            Assert.Equal(resumed.Player1.Id, resumedGame.ActivePlayer);
            Assert.Equal(interruptedGame.BoardModel, resumedGame.BoardModel);
            fixture.Clients.Verify(value => value.Client(WellKnownBotPlayers.ConnectionId), Times.Never);
            await fixture.Hub.ResignMatchAsync(session.Id.ToString());
        }

        [Fact]
        public async Task OldSocketDisconnectAfterReconnectPreservesCurrentTimersAndConnection()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var playerId = fixture.Session.Player1.Id;
            var matchId = fixture.Session.Id;
            var oldConnectionId = fixture.Session.Player1.ConnectionId!;
            fixture.Hub.Context = new HubCallerContextStub("replacement", playerId, matchId);
            await fixture.Hub.OnConnectedAsync();
            var connection = _playerConnRepo.Get(playerId)!;
            var lastSeen = connection.LastSeenUtc;
            var remainingGrace = connection.DisconnectGracePeriod;
            var turnKey = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Turn };
            Assert.True(_cancellationTokenService.TryGet(turnKey, out var turnTimer));

            // Act
            fixture.Hub.Context = new HubCallerContextStub(oldConnectionId, playerId, matchId);
            await fixture.Hub.OnDisconnectedAsync(null);

            // Assert
            Assert.Equal("replacement", connection.ConnectionId);
            Assert.Equal(lastSeen, connection.LastSeenUtc);
            Assert.Equal(remainingGrace, connection.DisconnectGracePeriod);
            Assert.True(_cancellationTokenService.TryGet(turnKey, out var currentTurnTimer));
            Assert.Same(turnTimer, currentTurnTimer);
            Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect
            }, out _));
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
        }

        [Fact]
        public async Task ExpiryWaitingForMatchLeaseCannotForfeitReplacementConnection()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var playerId = fixture.Session.Player1.Id;
            var matchId = fixture.Session.Id;
            var oldConnectionId = fixture.Session.Player1.ConnectionId!;
            using var timer = new CancellationTokenSource();
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };
            _cancellationTokenService.Store(key, timer);
            var lease = await _matchRepo.AcquireStateAsync(matchId, TestContext.Current.CancellationToken);

            // Act: expiry has already fired but must wait for the current match operation.
            var expiry = InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, oldConnectionId, timer);
            Assert.False(expiry.IsCompleted);
            _playerConnRepo.AddOrUpdate(playerId, "replacement");
            await lease.DisposeAsync();
            await expiry.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal("replacement", _playerConnRepo.Get(playerId)!.ConnectionId);
            Assert.False(_matchRepo.Get(matchId)!.IsMatchOver());
            _cancellationTokenService.Cancel(key);
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
        }

        [Fact]
        public async Task OldExpiryCannotCancelSecondDisconnectAndCurrentExpiryStillForfeits()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());
            var playerId = fixture.Session.Player1.Id;
            var matchId = fixture.Session.Id;
            var connectionId = fixture.Session.Player1.ConnectionId!;
            fixture.Hub.Context = new HubCallerContextStub(connectionId, playerId, matchId);
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };
            await fixture.Hub.OnDisconnectedAsync(null);
            Assert.True(_cancellationTokenService.TryGet(key, out var oldTimer));
            fixture.Hub.Context = new HubCallerContextStub("replacement", playerId, matchId);
            await fixture.Hub.OnConnectedAsync();
            await fixture.Hub.OnDisconnectedAsync(null);
            Assert.True(_cancellationTokenService.TryGet(key, out var currentTimer));
            var connection = _playerConnRepo.Get(playerId)!;
            var remainingGrace = connection.DisconnectGracePeriod;
            var lastSeen = connection.LastSeenUtc;

            // Act
            await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, connectionId, oldTimer!);
            // Duplicate callbacks must not restart the current grace period either.
            await fixture.Hub.OnDisconnectedAsync(null);

            // Assert
            Assert.True(_cancellationTokenService.TryGet(key, out var registered));
            Assert.Same(currentTimer, registered);
            Assert.False(currentTimer!.IsCancellationRequested);
            Assert.Equal(remainingGrace, connection.DisconnectGracePeriod);
            Assert.Equal(lastSeen, connection.LastSeenUtc);
            Assert.NotNull(_matchRepo.Get(matchId));
            await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, "replacement", currentTimer);
            Assert.Null(_matchRepo.Get(matchId));
            Assert.Null(_playerConnRepo.Get(playerId));
            _workQueueService.Verify(value => value.EnqueueRatingProcessingAsync(
                It.Is<MatchRecordContracts>(records => records.Player1.Id == matchId), It.IsAny<CancellationToken>()), Times.Once);
        }

        private static Task InvokeDisconnectExpiryAsync(MatchLobbyHub hub, Guid playerId, Guid matchId,
            string connectionId, CancellationTokenSource timer)
        {
            return hub.Lifecycle.HandlePermanentDisconnectAsync(playerId, matchId, connectionId, timer, TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PreStartTimeoutOrDisconnectRemovesLobbyWithoutRatingResult(bool disconnected)
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var matchId = fixture.Session.Id;
            var playerId = fixture.Session.Player1.Id;
            var connectionId = fixture.Session.Player1.ConnectionId!;

            // Act
            if (disconnected)
            {
                fixture.Hub.Context = new HubCallerContextStub(connectionId, playerId, matchId);
                await fixture.Hub.OnDisconnectedAsync(null);
                var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };
                Assert.True(_cancellationTokenService.TryGet(key, out var timer));
                await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, connectionId, timer!);
            }
            else
            {
                await InvokeTurnTimeoutAsync(fixture.Hub, matchId, playerId);
            }
            await fixture.Hub.JoinMatchAsync(matchId.ToString(), playerId.ToString());

            // Assert: the old lobby cannot recreate a session or award a no-show loss.
            Assert.False(_rankedService.TryFindMatchLobby(matchId, out _));
            Assert.Null(_matchRepo.Get(matchId));
            Assert.Null(_playerConnRepo.Get(playerId));
            Assert.NotNull(_playerConnRepo.Get(fixture.Session.Player2.Id));
            _workQueueService.Verify(value => value.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            _workQueueService.Verify(value => value.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(MatchModus.Normal, false)]
        [InlineData(MatchModus.Normal, true)]
        [InlineData(MatchModus.Ranked, false)]
        [InlineData(MatchModus.Ranked, true)]
        public async Task ConnectingAfterOpponentJoinedReceivesJoinInstruction(MatchModus modus, bool secondLobbyPlayerJoinedFirst)
        {
            // Arrange.
            var matchmaking = GetService(modus);
            var key = new QueueKey(MatchVariant.Backgammon, modus, MatchType.SevenPointGame);
            var entry = await matchmaking.JoinQueueAsync(_player1Id, key, TestContext.Current.CancellationToken);
            await matchmaking.JoinQueueAsync(_player2Id, key, TestContext.Current.CancellationToken);
            await matchmaking.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
            Assert.True(matchmaking.TryFindMatchLobby(entry.Id, out var lobby));
            Assert.NotNull(lobby);
            Assert.NotNull(lobby.Player2);
            var first = secondLobbyPlayerJoinedFirst ? lobby.Player2 : lobby.Player1;
            var second = secondLobbyPlayerJoinedFirst ? lobby.Player1 : lobby.Player2;
            var client = new Mock<ISingleClientProxy>();
            var clients = new Mock<IHubCallerClients>();
            clients.Setup(value => value.Client(It.IsAny<string>())).Returns(client.Object);
            clients.Setup(value => value.Group(It.IsAny<string>())).Returns(new Mock<IClientProxy>().Object);
            var groups = new Mock<IGroupManager>();
            var hub = new MatchLobbyHub(BuildServiceProvider(matchmaking, clients: clients.Object, groups: groups.Object))
            {
                Clients = clients.Object,
                Groups = groups.Object,
                Context = new HubCallerContextStub("first", first.Id, lobby.MatchId)
            };
            await hub.OnConnectedAsync();
            await hub.JoinMatchAsync(lobby.MatchId.ToString(), first.Id.ToString());
            Assert.False(_matchRepo.Get(lobby.MatchId)!.Player2.Claimed);
            client.Invocations.Clear();

            // Act.
            hub.Context = new HubCallerContextStub("second", second.Id, lobby.MatchId);
            await hub.OnConnectedAsync();

            // Assert.
            client.Verify(value => value.SendCoreAsync(ServerEventTypes.PlayerConnectedEvent,
                It.Is<object[]>(args => ((EventResponseContract<EventMatchLobbyPayload>)args[0]).Payload.AllowedCommands.Contains(ServerCommands.JoinMatchCommand)),
                It.IsAny<CancellationToken>()), Times.Once);
            groups.Verify(value => value.AddToGroupAsync("second", lobby.GroupName, It.IsAny<CancellationToken>()), Times.Once);
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = lobby.MatchId, PlayerId = second.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            await hub.JoinMatchAsync(lobby.MatchId.ToString(), second.Id.ToString());
            var session = _matchRepo.Get(lobby.MatchId)!;
            Assert.Equal(first.Id, session.Player1.Id);
            Assert.Equal(second.Id, session.Player2.Id);
            _cancellationTokenService.CancelForMatch(lobby.MatchId, CancellationTokenCategory.Turn);
        }

        [Theory]
        [InlineData(nameof(MatchLobbyHub.StartMatchAsync))]
        [InlineData(nameof(MatchLobbyHub.StartGameAsync))]
        [InlineData(nameof(MatchLobbyHub.RollAsync))]
        [InlineData(nameof(MatchLobbyHub.MoveAsync))]
        [InlineData(nameof(MatchLobbyHub.UndoMoveAsync))]
        [InlineData(nameof(MatchLobbyHub.EndTurnAsync))]
        [InlineData(nameof(MatchLobbyHub.ResignMatchAsync))]
        [InlineData(nameof(MatchLobbyHub.ResignGameAsync))]
        [InlineData(nameof(MatchLobbyHub.GameStateAsync))]
        [InlineData(nameof(MatchLobbyHub.MatchStateAsync))]
        [InlineData(nameof(MatchLobbyHub.OfferDoubleAsync))]
        [InlineData(nameof(MatchLobbyHub.AcceptDoubleAsync))]
        [InlineData(nameof(MatchLobbyHub.DeclineDoubleAsync))]
        public async Task InvalidMatchIdOnlySendsTheValidationError(string command)
        {
            // Arrange
            var client = new Mock<ISingleClientProxy>();
            var clients = new Mock<IHubCallerClients>();
            clients.Setup(value => value.Client(It.IsAny<string>())).Returns(client.Object);
            clients.Setup(value => value.Caller).Returns(client.Object);
            var hub = new MatchLobbyHub(BuildServiceProvider(_normalService, clients: clients.Object))
            {
                Clients = clients.Object,
                Context = new HubCallerContextStub("invalid", Guid.NewGuid())
            };
            const string invalid = "not-a-guid";
            var commands = new Dictionary<string, Func<Task>>
            {
                [nameof(MatchLobbyHub.StartMatchAsync)] = () => hub.StartMatchAsync(invalid),
                [nameof(MatchLobbyHub.StartGameAsync)] = () => hub.StartGameAsync(invalid),
                [nameof(MatchLobbyHub.RollAsync)] = () => hub.RollAsync(invalid),
                [nameof(MatchLobbyHub.MoveAsync)] = () => hub.MoveAsync(invalid, 0, 1),
                [nameof(MatchLobbyHub.UndoMoveAsync)] = () => hub.UndoMoveAsync(invalid),
                [nameof(MatchLobbyHub.EndTurnAsync)] = () => hub.EndTurnAsync(invalid),
                [nameof(MatchLobbyHub.ResignMatchAsync)] = () => hub.ResignMatchAsync(invalid),
                [nameof(MatchLobbyHub.ResignGameAsync)] = () => hub.ResignGameAsync(invalid),
                [nameof(MatchLobbyHub.GameStateAsync)] = () => hub.GameStateAsync(invalid),
                [nameof(MatchLobbyHub.MatchStateAsync)] = () => hub.MatchStateAsync(invalid),
                [nameof(MatchLobbyHub.OfferDoubleAsync)] = () => hub.OfferDoubleAsync(invalid),
                [nameof(MatchLobbyHub.AcceptDoubleAsync)] = () => hub.AcceptDoubleAsync(invalid),
                [nameof(MatchLobbyHub.DeclineDoubleAsync)] = () => hub.DeclineDoubleAsync(invalid)
            };

            // Act
            await commands[command]();

            // Assert
            // Continuing with an empty match ID would report a second error for the missing match.
            client.Verify(value => value.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SecondLobbyPlayerJoiningFirstCancelsOnlyTheirJoinTimer()
        {
            // Arrange
            var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame);
            var entry = await _normalService.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
            await _normalService.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
            await _normalService.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
            Assert.True(_normalService.TryFindMatchLobby(entry.Id, out var lobby));
            using var firstTimer = new CancellationTokenSource();
            using var secondTimer = new CancellationTokenSource();
            _cancellationTokenService.Store(new CancellationTokenKey
            {
                MatchId = lobby!.MatchId, PlayerId = lobby.Player1.Id, Category = CancellationTokenCategory.Turn
            }, firstTimer);
            _cancellationTokenService.Store(new CancellationTokenKey
            {
                MatchId = lobby.MatchId, PlayerId = lobby.Player2!.Id, Category = CancellationTokenCategory.Turn
            }, secondTimer);
            var clients = new Mock<IHubCallerClients>();
            clients.Setup(value => value.Group(It.IsAny<string>())).Returns(new Mock<IClientProxy>().Object);
            var hub = new MatchLobbyHub(BuildServiceProvider(_normalService, clients: clients.Object))
            {
                Clients = clients.Object,
                Groups = new Mock<IGroupManager>().Object,
                Context = new HubCallerContextStub("second", lobby.Player2.Id, lobby.MatchId)
            };

            // Act
            await hub.JoinMatchAsync(lobby.MatchId.ToString(), lobby.Player2.Id.ToString());

            // Assert
            Assert.False(firstTimer.IsCancellationRequested);
            Assert.True(secondTimer.IsCancellationRequested);
            Assert.NotNull(_matchRepo.Get(lobby.MatchId));
            _playerConnRepo.AddOrUpdate(lobby.Player1.Id, "first");
            var deadline = (await hub.Lifecycle.RegisterJoinDeadlineAsync(lobby, _matchRepo.Get(lobby.MatchId), lobby.Player1.Id, "first"))!;
            using var generation = deadline.Token;
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);
            await hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
            Assert.False(_normalService.TryFindMatchLobby(lobby.MatchId, out _));
        }

        [Fact]
        public async Task UnregisteredExpiryCannotConsumeCurrentTimerEvenWithSameConnectionId()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var playerId = fixture.Session.Player1.Id;
            var matchId = fixture.Session.Id;
            using var staleTimer = new CancellationTokenSource();
            using var currentTimer = new CancellationTokenSource();
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };
            _cancellationTokenService.Store(key, currentTimer);

            // Act
            await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, fixture.Session.Player1.ConnectionId!, staleTimer);

            // Assert
            Assert.True(_cancellationTokenService.TryGet(key, out var registered));
            Assert.Same(currentTimer, registered);
            Assert.NotNull(_playerConnRepo.Get(playerId));
            Assert.False(_matchRepo.Get(matchId)!.IsMatchOver());
            _cancellationTokenService.Cancel(key);
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
        }

        [Fact]
        public async Task HumanMatchExpiryResignsOnlyTheSpecifiedMatch()
        {
            // Arrange
            var other = await CreatePersistenceFixture();
            var fixture = await CreatePersistenceFixture();
            var playerId = fixture.Session.Player1.Id;
            var matchId = fixture.Session.Id;
            var connectionId = fixture.Session.Player1.ConnectionId!;
            _playerConnRepo.AddOrUpdate(playerId, connectionId);
            fixture.Hub.Context = new HubCallerContextStub(connectionId, playerId, matchId);
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };

            // Act
            await fixture.Hub.OnDisconnectedAsync(null);
            Assert.True(_cancellationTokenService.TryGet(key, out var timer));
            await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, connectionId, timer!);

            // Assert
            Assert.Null(_matchRepo.Get(matchId));
            Assert.False(_matchRepo.Get(other.Session.Id)!.IsMatchOver());
            Assert.False(_cancellationTokenService.TryGet(key, out _));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task BothDisconnectedWaitForBothDeadlinesOrSurvivingReconnect(bool reverseOrder, bool reconnect)
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture();
            var matchId = fixture.Session.Id;
            var first = reverseOrder ? fixture.Session.Player2 : fixture.Session.Player1;
            var second = reverseOrder ? fixture.Session.Player1 : fixture.Session.Player2;
            foreach (var player in new[] { first, second })
            {
                _playerConnRepo.AddOrUpdate(player.Id, player.ConnectionId);
                fixture.Hub.Context = new HubCallerContextStub(player.ConnectionId, player.Id, matchId);
                await fixture.Hub.OnDisconnectedAsync(null);
            }
            var firstKey = new CancellationTokenKey { MatchId = matchId, PlayerId = first.Id, Category = CancellationTokenCategory.Disconnect };
            var secondKey = new CancellationTokenKey { MatchId = matchId, PlayerId = second.Id, Category = CancellationTokenCategory.Disconnect };
            Assert.NotNull(_matchRepo.Get(matchId));
            Assert.True(_cancellationTokenService.TryGet(firstKey, out var firstTimer));
            Assert.True(_cancellationTokenService.TryGet(secondKey, out var secondTimer));

            // Act.
            await InvokeDisconnectExpiryAsync(fixture.Hub, first.Id, matchId, first.ConnectionId, firstTimer!);
            Assert.NotNull(_matchRepo.Get(matchId));
            Assert.Empty(_completedMatches);
            // The expired player cannot revive their seat while the other still has grace.
            fixture.Hub.Context = new HubCallerContextStub("too-late", first.Id, matchId);
            await fixture.Hub.OnConnectedAsync();
            Assert.Equal(first.ConnectionId, _playerConnRepo.Get(first.Id)!.ConnectionId);
            Assert.True(_cancellationTokenService.TryGet(firstKey, out _));
            if (reconnect)
            {
                fixture.Hub.Context = new HubCallerContextStub("returned", second.Id, matchId);
                await fixture.Hub.OnConnectedAsync();
            }
            else
            {
                await InvokeDisconnectExpiryAsync(fixture.Hub, second.Id, matchId, second.ConnectionId, secondTimer!);
            }

            // Assert.
            Assert.Null(_matchRepo.Get(matchId));
            Assert.False(_cancellationTokenService.TryGet(firstKey, out _));
            Assert.False(_cancellationTokenService.TryGet(secondKey, out _));
            if (reconnect)
            {
                Assert.Single(_completedMatches);
            }
            else
            {
                Assert.Empty(_completedMatches);
            }
        }

        [Fact]
        public async Task BothHumansCanReconnectWithinGrace()
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture();
            var matchId = fixture.Session.Id;
            var players = new[] { fixture.Session.Player1, fixture.Session.Player2 };
            foreach (var player in players)
            {
                _playerConnRepo.AddOrUpdate(player.Id, player.ConnectionId);
                fixture.Hub.Context = new HubCallerContextStub(player.ConnectionId, player.Id, matchId);
                await fixture.Hub.OnDisconnectedAsync(null);
            }

            // Act.
            foreach (var player in players)
            {
                fixture.Hub.Context = new HubCallerContextStub(Guid.NewGuid().ToString(), player.Id, matchId);
                await fixture.Hub.OnConnectedAsync();
            }

            // Assert.
            Assert.False(_matchRepo.Get(matchId)!.IsMatchOver());
            Assert.Empty(_completedMatches);
            foreach (var player in players)
            {
                Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
                {
                    MatchId = matchId, PlayerId = player.Id, Category = CancellationTokenCategory.Disconnect
                }, out _));
            }
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = matchId, PlayerId = fixture.Session.Player1.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ReconnectRestoresOnlyPendingNextGameAcceptanceDeadline(bool player2Accepted, bool acceptedPlayerReconnects)
        {
            // Arrange.
            var (session, hub1, hub2, _, _) = await SetupPlayerVsPlayerMatchSession(
                MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame, _player1Id, _player2Id);
            var matchId = session.Id;
            await hub1.ResignGameAsync(matchId.ToString());
            var accepted = player2Accepted ? session.Player2 : session.Player1;
            var pending = player2Accepted ? session.Player1 : session.Player2;
            var acceptingHub = player2Accepted ? hub2 : hub1;
            var pendingHub = player2Accepted ? hub1 : hub2;
            await acceptingHub.StartGameAsync(matchId.ToString());
            var acceptedKey = new CancellationTokenKey
            {
                MatchId = matchId, PlayerId = accepted.Id, Category = CancellationTokenCategory.Turn
            };
            Assert.False(_cancellationTokenService.TryGet(acceptedKey, out _));
            var reconnecting = acceptedPlayerReconnects ? accepted : pending;
            var reconnectingHub = acceptedPlayerReconnects ? acceptingHub : pendingHub;
            reconnectingHub.Context = new HubCallerContextStub(reconnecting.ConnectionId, reconnecting.Id, matchId);
            await reconnectingHub.OnDisconnectedAsync(null);

            // Act.
            reconnectingHub.Context = new HubCallerContextStub("replacement", reconnecting.Id, matchId);
            await reconnectingHub.OnConnectedAsync();

            // Assert.
            Assert.False(_cancellationTokenService.TryGet(acceptedKey, out _));
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = matchId, PlayerId = pending.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            await pendingHub.StartGameAsync(matchId.ToString());
            Assert.Equal(2, _matchRepo.Get(matchId)!.GameRound);
            Assert.Empty(_completedMatches);
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
            _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Disconnect);
        }

        [Theory]
        [InlineData(MatchType.CashGame, true, 2)]
        [InlineData(MatchType.SevenPointGame, true, 2)]
        [InlineData(MatchType.CashGame, false, 6)]
        [InlineData(MatchType.SevenPointGame, false, 6)]
        public async Task CubeTimeoutPassesButExplicitResignationUsesBoard(MatchType type, bool timeout, int expected)
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture(type: type);
            var id = fixture.Session.Id;
            await using (var lease = await _matchRepo.AcquireStateAsync(id, TestContext.Current.CancellationToken))
            {
                var session = lease.Get()!;
                var board = Assert.IsAssignableFrom<IDoublingCubeModel>(session.GetGameSession(session.GameRound)!.BoardModel);
                board.AcceptDoublingCubeOffer(true);
                Assert.IsAssignableFrom<IDoubleCubeMatchSession>(session).OfferDouble(session.Player1.Id);
                Assert.True(lease.Commit());
            }

            // Act.
            if (timeout)
            {
                await InvokeTurnTimeoutAsync(fixture.Hub, id, fixture.Session.Player2.Id);
            }
            else
            {
                fixture.Hub.Context = new HubCallerContextStub(fixture.Session.Player2.ConnectionId);
                await fixture.Hub.ResignGameAsync(id.ToString());
            }

            // Assert.
            var result = _matchRepo.Get(id) ?? _completedMatches[id];
            Assert.Equal(expected, result.Player1.Points);
            Assert.Equal(timeout ? GameResult.DoubleDeclined : GameResult.Resign, result.GetGameSession(1)!.Result.WinnerResult);
            Assert.False(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(result).IsDoubleOfferPending);
            Assert.Equal(type == MatchType.CashGame, result.IsMatchOver());
            _cancellationTokenService.CancelForMatch(id, CancellationTokenCategory.Turn);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task BothElapsedDeadlinesAreInconclusiveBeforeSecondCallback(bool reverseOrder)
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture();
            var matchId = fixture.Session.Id;
            var players = new[] { fixture.Session.Player1, fixture.Session.Player2 };
            foreach (var player in players)
            {
                _playerConnRepo.AddOrUpdate(player.Id, player.ConnectionId);
                fixture.Hub.Context = new HubCallerContextStub(player.ConnectionId, player.Id, matchId);
                await fixture.Hub.OnDisconnectedAsync(null);
                _playerConnRepo.Get(player.Id)!.LastSeenUtc = _deadlineClock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(1);
            }
            var first = players[reverseOrder ? 1 : 0];
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = first.Id, Category = CancellationTokenCategory.Disconnect };
            Assert.True(_cancellationTokenService.TryGet(key, out var timer));

            // Act.
            await InvokeDisconnectExpiryAsync(fixture.Hub, first.Id, matchId, first.ConnectionId, timer!);

            // Assert.
            Assert.Null(_matchRepo.Get(matchId));
            Assert.Empty(_completedMatches);
            Assert.All(players, player => Assert.Null(_playerConnRepo.Get(player.Id)));
        }

        [Fact]
        public async Task NonparticipantDisconnectAndExpiryCannotChangeMatchOrConnection()
        {
            // Arrange
            var fixture = await CreatePersistenceFixture();
            var playerId = Guid.NewGuid();
            var matchId = fixture.Session.Id;
            _playerConnRepo.AddOrUpdate(playerId, "unrelated");
            fixture.Hub.Context = new HubCallerContextStub("unrelated", playerId, matchId);
            var key = new CancellationTokenKey { MatchId = matchId, PlayerId = playerId, Category = CancellationTokenCategory.Disconnect };

            // Act / Assert: the socket callback must not start a timer.
            await fixture.Hub.OnDisconnectedAsync(null);
            Assert.False(_cancellationTokenService.TryGet(key, out _));
            using var timer = new CancellationTokenSource();
            _cancellationTokenService.Store(key, timer);
            await InvokeDisconnectExpiryAsync(fixture.Hub, playerId, matchId, "unrelated", timer);
            Assert.NotNull(_playerConnRepo.Get(playerId));
            Assert.False(_matchRepo.Get(matchId)!.IsMatchOver());
            _cancellationTokenService.Cancel(key);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RankedBotReconnectWhileWaitingForHumanAcceptanceRestoresOnlyHumanTimer(bool betweenGames)
        {
            // Arrange.
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            if (betweenGames)
            {
                await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());
                await fixture.Hub.ResignGameAsync(fixture.Session.Id.ToString());
            }
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            var session = setupLease.Get()!;
            _cancellationTokenService.CancelForMatch(session.Id, CancellationTokenCategory.Turn);
            await setupLease.DisposeAsync();
            fixture.Hub.Context = new HubCallerContextStub("reconnected-human", session.Player1.Id, session.Id);

            // Act.
            await fixture.Hub.OnConnectedAsync();

            // Assert.
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = session.Id, PlayerId = session.Player1.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = session.Id, PlayerId = session.Player2.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            if (!betweenGames)
            {
                await fixture.Hub.StartMatchAsync(session.Id.ToString());
            }
            await fixture.Hub.ResignMatchAsync(session.Id.ToString());
        }

        [Fact]
        public async Task RankedBotHumanTimeoutPublishesRatingResult()
        {
            // Arrange.
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());

            // Act.
            await InvokeTurnTimeoutAsync(fixture.Hub, fixture.Session.Id, fixture.Session.Player1.Id);
            var timedOutGame = _matchRepo.Get(fixture.Session.Id)!;
            Assert.Equal(GamePhase.GameOver, timedOutGame.GetGameSession(timedOutGame.GameRound)!.Phase);
            await InvokeTurnTimeoutAsync(fixture.Hub, fixture.Session.Id, fixture.Session.Player1.Id);

            // Assert.
            Assert.Null(_matchRepo.Get(fixture.Session.Id));
            _workQueueService.Verify(value => value.EnqueueRatingProcessingAsync(
                It.Is<MatchRecordContracts>(records => records.Player1.Id == fixture.Session.Id), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(true, false, false)]
        [InlineData(false, false, false)]
        [InlineData(true, true, false)]
        [InlineData(true, false, true)]
        [InlineData(false, false, true)]
        [InlineData(true, true, true)]
        public async Task RankedBotAutomaticallyRespondsToHumanDouble(bool accepts, bool serviceFails, bool reconnect)
        {
            // Arrange.
            var bot = new Mock<IBotService>();
            bot.Setup(value => value.ShouldTakeDouble(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(accepts);
            if (serviceFails)
            {
                bot.Setup(value => value.ShouldTakeDouble(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new HttpRequestException("Bot service unavailable."));
            }
            var fixture = await CreatePersistenceFixture(modus: MatchModus.Ranked, botOpponent: true, botService: bot.Object);
            if (reconnect)
            {
                await using var lease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
                var match = lease.Get()!;
                Assert.IsAssignableFrom<IDoubleCubeMatchSession>(match).OfferDouble(match.Player1.Id);
                Assert.True(lease.Commit());
                fixture.Hub.Context = new HubCallerContextStub("player1", match.Player1.Id, match.Id);
            }

            // Act.
            if (reconnect)
            {
                await fixture.Hub.OnConnectedAsync();
            }
            else
            {
                await fixture.Hub.OfferDoubleAsync(fixture.Session.Id.ToString());
            }

            // Assert.
            bot.Verify(value => value.ShouldTakeDouble(It.IsAny<IMatchSessionModel>(), _player2Id, It.IsAny<CancellationToken>()), Times.Once);
            var stored = _matchRepo.Get(fixture.Session.Id)!;
            Assert.False(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(stored).IsDoubleOfferPending);
            Assert.Equal(accepts ? GamePhase.WaitingForRoll : GamePhase.GameOver, stored.GetGameSession(stored.GameRound)!.Phase);
            if (accepts)
            {
                Assert.Equal(stored.Player1.Id, stored.GetGameSession(stored.GameRound)!.ActivePlayer);
                Assert.Equal(2, Assert.IsAssignableFrom<IDoubleCubeMatchSession>(stored).GetDoublingCubeValue());
            }
            bot.Verify(value => value.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
            fixture.Client.Verify(value => value.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = stored.Id, PlayerId = stored.Player1.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = stored.Id, PlayerId = stored.Player2.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            await fixture.Hub.ResignMatchAsync(stored.Id.ToString());
        }

        [Fact]
        public async Task RankedBotAcceptsNextGameAutomatically()
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture(modus: MatchModus.Ranked, botOpponent: true, botService: new SimpleBotService());
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            fixture.Session.ResignGame(fixture.Session.Player2.Id);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();

            // Act.
            await fixture.Hub.StartGameAsync(fixture.Session.Id.ToString());

            // Assert.
            Assert.Equal(2, _matchRepo.Get(fixture.Session.Id)!.GameRound);
            await fixture.Hub.ResignMatchAsync(fixture.Session.Id.ToString());
        }

        [Fact]
        public async Task RankedBotTiedOpeningRollsCanBeRetried()
        {
            // Arrange.
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var dice = new Mock<IDiceService>();
            dice.SetupSequence(value => value.Roll(1, 6)).Returns([3]).Returns([3]).Returns([6]).Returns([1]);
            var factory = new Mock<IDiceServiceFactory>();
            factory.Setup(value => value.Create(It.IsAny<DiceServiceType>())).Returns(dice.Object);
            var hub = new MatchLobbyHub(BuildServiceProvider(_rankedService, factory.Object, new SimpleBotService(), clients: fixture.Clients.Object))
            {
                Clients = fixture.Hub.Clients, Groups = fixture.Hub.Groups, Context = fixture.Hub.Context
            };

            // Act.
            await hub.StartMatchAsync(fixture.Session.Id.ToString());
            var tied = _matchRepo.Get(fixture.Session.Id)!;
            Assert.True(_rankedService.TryFindMatchLobby(tied.Id, out _));
            Assert.True(_rankedService.TryFindMatchLobby(fixture.QueueId, out _));
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = tied.Id, PlayerId = tied.Player1.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = tied.Id, PlayerId = tied.Player2.Id, Category = CancellationTokenCategory.Turn
            }, out _));
            await hub.StartMatchAsync(fixture.Session.Id.ToString());

            // Assert.
            Assert.Null(tied.Player1.StartDiceRoll);
            Assert.Null(tied.Player2.StartDiceRoll);
            Assert.Null(tied.StartedAt);
            Assert.NotNull(_matchRepo.Get(fixture.Session.Id)!.StartedAt);
            await hub.ResignMatchAsync(fixture.Session.Id.ToString());
        }

        private async Task<(IMatchSessionModel Session, MatchLobbyHub Hub, Mock<IHubCallerClients> Clients, Guid QueueId)> CreateBotLobbyFixture(
            MatchModus modus, bool botStarts = false, IBotService? botService = null)
        {
            var playerId = Guid.NewGuid();
            var service = GetService(modus);
            var entry = await service.JoinQueueAsync(playerId, new QueueKey(MatchVariant.Backgammon, modus, MatchType.SevenPointGame, BotLevel.Hard));
            await service.MatchQueuedPlayersAsync();
            Assert.True(service.TryFindMatchLobby(entry.Id, out var lobby));
            var dice = new Mock<IDiceService>();
            dice.SetupSequence(value => value.Roll(1, 6)).Returns([botStarts ? 1 : 6]).Returns([botStarts ? 6 : 1]);
            var factory = new Mock<IDiceServiceFactory>();
            factory.Setup(value => value.Create(It.IsAny<DiceServiceType>())).Returns(dice.Object);
            var clients = new Mock<IHubCallerClients>();
            var client = new Mock<ISingleClientProxy>();
            clients.Setup(value => value.Client(It.IsAny<string>())).Returns(client.Object);
            clients.Setup(value => value.Caller).Returns(client.Object);
            clients.Setup(value => value.Group(It.IsAny<string>())).Returns(client.Object);
            var hub = new MatchLobbyHub(BuildServiceProvider(service, factory.Object, botService ?? new SimpleBotService(), clients: clients.Object))
            {
                Clients = clients.Object,
                Groups = new Mock<IGroupManager>().Object,
                // A human connection may be GUID-shaped; only the reserved marker identifies bots.
                Context = new HubCallerContextStub(Guid.NewGuid().ToString())
            };
            await hub.JoinMatchAsync(lobby!.MatchId.ToString(), playerId.ToString());
            var session = _matchRepo.Get(lobby.MatchId)!;
            Assert.True(session.Player2.IsBot);
            return (session, hub, clients, entry.Id);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task StateQueryRespondsOnlyToCallingPlayer(bool matchState, bool player2Calls)
        {
            // Arrange
            var fixture = await CreatePersistenceFixture(player2Starts: player2Calls);
            var round = fixture.Session.GetGameSession(1)!;
            await using (var lease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken))
            {
                var game = lease.Get()!.GetGameSession(1)!;
                game.SetDiceRolls([1, 2], !player2Calls);
                Assert.True(lease.Commit());
            }

            var clients = Mock.Get(fixture.Hub.Clients);
            clients.Invocations.Clear();
            fixture.Client.Invocations.Clear();
            var eventName = matchState ? ServerEventTypes.MatchStateEvent : ServerEventTypes.GameStateEvent;

            // Act
            if (matchState)
            {
                await fixture.Hub.MatchStateAsync(fixture.Session.Id.ToString());
            }
            else
            {
                await fixture.Hub.GameStateAsync(fixture.Session.Id.ToString());
            }

            // Assert
            clients.Verify(value => value.Client(player2Calls ? "player2" : "player1"), Times.Once);
            clients.Verify(value => value.Client(player2Calls ? "player1" : "player2"), Times.Never);
            fixture.Client.Verify(value => value.SendCoreAsync(eventName, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            if (!matchState)
            {
                var invocation = Assert.Single(fixture.Client.Invocations);
                var args = Assert.IsType<object[]>(invocation.Arguments[1]);
                var response = Assert.IsType<EventResponseContract<EventGameStatePayload>>(Assert.Single(args));
                Assert.Equal(round.ActivePlayer, response.Payload.ActiveTurn);
                Assert.NotEmpty(response.Payload.MoveSequences);
                Assert.Contains(ServerCommands.MoveCommand, response.Payload.AllowedCommands);
            }
        }

        [Fact]
        public async Task DisconnectedCallerStopsWaitingForMatchStart()
        {
            // Arrange
            var fixture = await CreatePersistenceFixture(startMatch: false);
            var match = fixture.Session;
            using var connection = new CancellationTokenSource();
            fixture.Hub.Context = new HubCallerContextStub(match.Player1.ConnectionId, match.Player1.Id, match.Id, connection.Token);
            await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var start = fixture.Hub.StartMatchAsync(match.Id.ToString());
            Assert.False(start.IsCompleted);

            // Act
            connection.Cancel();
            await start.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Assert
            Assert.Null(lease.Get()!.Player1.StartDiceRoll);
            fixture.Client.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task MatchHubWaitsForRepositoryLockBeforeReadingStartingState()
        {
            // Arrange
            var fixture = await CreatePersistenceFixture(startMatch: false);
            var id = fixture.Session.Id;
            var lease = await _matchRepo.AcquireStateAsync(id, TestContext.Current.CancellationToken);

            // Act
            var start = fixture.Hub.StartMatchAsync(id.ToString());
            Assert.False(start.IsCompleted);
            var latest = lease.Get()!;
            latest.Player2.AcceptNextGame();
            Assert.True(lease.Commit());
            await lease.DisposeAsync();
            await start.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Assert
            Assert.True(_matchRepo.Get(id)!.Player2.NextGameAccepted);
        }

        [Fact]
        public async Task MatchHubCommitsStartingRollBeforeWaitingNotification()
        {
            var fixture = await CreatePersistenceFixture(startMatch: false);
            var waiting = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.MatchWaitingEvent);

            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());

            var stored = Assert.Single(waiting);
            Assert.Equal(2, stored.Player1.StartDiceRoll);
            Assert.True(stored.Player1.NextGameAccepted);
            Assert.Null(stored.Player2.StartDiceRoll);

            fixture.Hub.Context = new HubCallerContextStub(fixture.Session.Player2.ConnectionId);
            var started = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStartedEvent);
            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());

            Assert.NotEmpty(started);
            Assert.All(started, match =>
            {
                Assert.Equal(2, match.Player1.StartDiceRoll);
                Assert.Equal(1, match.Player2.StartDiceRoll);
                Assert.NotNull(match.GetGameSession(match.GameRound));
            });
        }

        [Fact]
        public async Task MatchHubClearsTiedStartingRollsBeforeWaitingNotification()
        {
            var fixture = await CreatePersistenceFixture(startMatch: false);
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            fixture.Session.Player2.SetStartDiceRoll(2);
            fixture.Session.Player2.AcceptNextGame();
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var waiting = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.MatchWaitingForStartEvent);

            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());

            Assert.NotEmpty(waiting);
            Assert.All(waiting, match =>
            {
                Assert.Null(match.Player1.StartDiceRoll);
                Assert.Null(match.Player2.StartDiceRoll);
                Assert.True(match.Player1.NextGameAccepted);
                Assert.True(match.Player2.NextGameAccepted);
                Assert.Null(match.GetGameSession(match.GameRound));
            });

            foreach (var player in new[] { fixture.Session.Player1, fixture.Session.Player2 })
            {
                Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
                {
                    MatchId = fixture.Session.Id, PlayerId = player.Id, Category = CancellationTokenCategory.Turn
                }, out _));
            }

            await fixture.Hub.StartMatchAsync(fixture.Session.Id.ToString());
            var waitingForOpponent = _matchRepo.Get(fixture.Session.Id)!;
            Assert.Null(waitingForOpponent.StartedAt);
            Assert.Equal(1, waitingForOpponent.Player1.StartDiceRoll);
            Assert.Null(waitingForOpponent.Player2.StartDiceRoll);
            Assert.False(waitingForOpponent.IsAllowedCommand(waitingForOpponent.Player1.Id, ServerCommands.StartMatchCommand));
            Assert.True(waitingForOpponent.IsAllowedCommand(waitingForOpponent.Player2.Id, ServerCommands.StartMatchCommand));
            Assert.False(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = fixture.Session.Id, PlayerId = fixture.Session.Player1.Id, Category = CancellationTokenCategory.Turn
            }, out _));
        }

        [Theory]
        [InlineData(ServerCommands.StartMatchCommand)]
        [InlineData(ServerCommands.StartGameCommand)]
        [InlineData(ServerCommands.AcceptDoubleCommand)]
        [InlineData(ServerCommands.DeclineDoubleCommand)]
        [InlineData(ServerCommands.OfferDoubleCommand)]
        public async Task InvalidCommandPreservesTurnDeadline(string command)
        {
            // Arrange.
            var fixture = await CreatePersistenceFixture();
            await fixture.Hub.RollAsync(fixture.Session.Id.ToString());
            var key = new CancellationTokenKey
            {
                MatchId = fixture.Session.Id, PlayerId = fixture.Session.Player1.Id, Category = CancellationTokenCategory.Turn
            };
            using var timer = new CancellationTokenSource();
            _cancellationTokenService.Store(key, timer);

            // Act.
            var id = fixture.Session.Id.ToString();
            switch (command)
            {
                case ServerCommands.StartMatchCommand: await fixture.Hub.StartMatchAsync(id); break;
                case ServerCommands.StartGameCommand: await fixture.Hub.StartGameAsync(id); break;
                case ServerCommands.AcceptDoubleCommand: await fixture.Hub.AcceptDoubleAsync(id); break;
                case ServerCommands.DeclineDoubleCommand: await fixture.Hub.DeclineDoubleAsync(id); break;
                case ServerCommands.OfferDoubleCommand: await fixture.Hub.OfferDoubleAsync(id); break;
            }

            // Assert.
            Assert.False(timer.IsCancellationRequested);
            Assert.True(_cancellationTokenService.TryGet(key, out var current));
            Assert.Same(timer, current);
        }

        [Fact]
        public async Task MatchHubCommitsNextGameAcceptanceBeforeWaitingNotification()
        {
            var fixture = await CreatePersistenceFixture();
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            fixture.Session.ResignGame(fixture.Session.Player1.Id);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var waiting = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameWaitingEvent);

            await fixture.Hub.StartGameAsync(fixture.Session.Id.ToString());

            var stored = Assert.Single(waiting);
            Assert.True(stored.Player1.NextGameAccepted);
            Assert.False(stored.Player2.NextGameAccepted);

            fixture.Hub.Context = new HubCallerContextStub(fixture.Session.Player2.ConnectionId);
            var started = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStartedEvent);
            await fixture.Hub.StartGameAsync(fixture.Session.Id.ToString());

            Assert.NotEmpty(started);
            Assert.All(started, match => Assert.Equal(2, match.GameRound));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MatchHubCommitsMoveBeforeGameStateNotification(bool player2Starts)
        {
            var fixture = await CreatePersistenceFixture(player2Starts: player2Starts);
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            var game = fixture.Session.GetGameSession(fixture.Session.GameRound)!;
            game.SetDiceRolls([2, 1], !player2Starts);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var move = game.GetLegalMoveSequences(!player2Starts).First().Moves.First();
            var expected = (IMatchSessionModel)fixture.Session.Clone();
            expected.MoveCheckers(game.ActivePlayer, move.From, move.To);
            var expectedGame = expected.GetGameSession(expected.GameRound)!;
            var notifications = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStateEvent);
            var positions = player2Starts
                ? BoardBroker.InvertFromToMove(game.Modus, move.From, move.To)
                : (move.From, move.To);

            await fixture.Hub.MoveAsync(fixture.Session.Id.ToString(), positions.Item1, positions.Item2);

            Assert.NotEmpty(notifications);
            Assert.All(notifications, match =>
            {
                var storedGame = match.GetGameSession(match.GameRound)!;
                Assert.Equal(expectedGame.BoardModel, storedGame.BoardModel);
                Assert.Equal(expectedGame.Phase, storedGame.Phase);
                Assert.Equal(expectedGame.DiceRolls.Select(roll => (roll.Roll, roll.Used)),
                    storedGame.DiceRolls.Select(roll => (roll.Roll, roll.Used)));
                Assert.Equal(expectedGame.BoardModel.History.ToString(), storedGame.BoardModel.History.ToString());
            });
        }

        [Fact]
        public async Task MatchHubRejectedMovePreservesCommittedState()
        {
            var fixture = await CreatePersistenceFixture();
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            var game = fixture.Session.GetGameSession(fixture.Session.GameRound)!;
            game.SetDiceRolls([2, 1], true);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var notifications = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStateEvent);

            await fixture.Hub.MoveAsync(fixture.Session.Id.ToString(), -99, -98);

            var storedGame = _matchRepo.Get(fixture.Session.Id)!.GetGameSession(fixture.Session.GameRound)!;
            Assert.Empty(notifications);
            Assert.Equal(game.BoardModel, storedGame.BoardModel);
            Assert.Equal(game.Phase, storedGame.Phase);
            Assert.Equal(game.BoardModel.History.ToString(), storedGame.BoardModel.History.ToString());
            Assert.Equal(game.DiceRolls.Select(roll => (roll.Roll, roll.Used)),
                storedGame.DiceRolls.Select(roll => (roll.Roll, roll.Used)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(WorkQueueType.GameCompleted)]
        [InlineData(WorkQueueType.MatchCompleted)]
        [InlineData(WorkQueueType.StatsUpdated)]
        [InlineData(WorkQueueType.RatingUpdated)]
        public async Task MatchCompletionReusesRecordsAndAttemptsAllQueuesAfterFailure(WorkQueueType? failedQueue)
        {
            // Arrange
            var fixture = await CreatePersistenceFixture(modus: MatchModus.Ranked);
            GameRecordContracts? gameRecords = null;
            MatchRecordContracts? matchRecords = null;
            MatchRecordContracts? statsRecords = null;
            MatchRecordContracts? ratingRecords = null;
            Task Publish(WorkQueueType queue) => failedQueue == queue
                ? Task.FromException(new InvalidOperationException("Queue unavailable."))
                : Task.CompletedTask;
            _workQueueService.Setup(service => service.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<GameRecordContracts, CancellationToken>((records, _) => gameRecords = records)
                .Returns(() => Publish(WorkQueueType.GameCompleted));
            _workQueueService.Setup(service => service.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<MatchRecordContracts, CancellationToken>((records, _) => matchRecords = records)
                .Returns(() => Publish(WorkQueueType.MatchCompleted));
            _workQueueService.Setup(service => service.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<MatchRecordContracts, CancellationToken>((records, _) => statsRecords = records)
                .Returns(() => Publish(WorkQueueType.StatsUpdated));
            _workQueueService.Setup(service => service.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<MatchRecordContracts, CancellationToken>((records, _) => ratingRecords = records)
                .Returns(() => Publish(WorkQueueType.RatingUpdated));

            // Act
            await fixture.Hub.ResignMatchAsync(fixture.Session.Id.ToString());

            // Assert
            Assert.NotNull(gameRecords);
            Assert.NotNull(matchRecords);
            Assert.Same(matchRecords, statsRecords);
            Assert.Same(matchRecords, ratingRecords);
            Assert.Equal(fixture.Session.Id, matchRecords.Player1.Id);
            Assert.Equal(fixture.Session.Player1.Id, matchRecords.Player1.PlayerId);
            Assert.Equal(fixture.Session.Player2.Id, matchRecords.Player2.PlayerId);
            Assert.Equal(gameRecords.Player1.Id, Assert.Single(matchRecords.Player1.Games!).Id);
            Assert.Equal(gameRecords.Player2.Id, Assert.Single(matchRecords.Player2.Games!).Id);
            _workQueueService.Verify(service => service.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(service => service.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(service => service.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(service => service.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            fixture.Client.Verify(client => client.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()),
                failedQueue.HasValue ? Times.Once() : Times.Never());
            Assert.Null(_matchRepo.Get(fixture.Session.Id));
        }

        [Theory]
        [InlineData("match-ended", false)]
        [InlineData("force-disconnect", false)]
        [InlineData("group-removal", false)]
        [InlineData("publication-error", false)]
        [InlineData("force-disconnect", true)]
        public async Task CompletedMatchCleanupSurvivesExternalFailures(string failure, bool botOpponent)
        {
            // Arrange
            var fixture = await CreatePersistenceFixture(botOpponent: botOpponent);
            var match = fixture.Session;
            _playerConnRepo.AddOrUpdate(match.Player1.Id, match.Player1.ConnectionId);
            _playerConnRepo.AddOrUpdate(match.Player2.Id, match.Player2.ConnectionId);
            var groups = Mock.Get(fixture.Hub.Groups);
            var failedEvent = failure switch
            {
                "match-ended" => ServerEventTypes.MatchEndedEvent,
                "force-disconnect" => ServerEventTypes.ForceDisconnectEvent,
                "publication-error" => ServerEventTypes.ErrorEvent,
                _ => null
            };
            if (failedEvent != null)
            {
                fixture.Client.Setup(client => client.SendCoreAsync(failedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("Notification failed."));
            }
            if (failure == "group-removal")
            {
                groups.Setup(group => group.RemoveFromGroupAsync(match.Player1.ConnectionId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("Group removal failed."));
            }
            if (failure == "publication-error")
            {
                _workQueueService.Setup(queue => queue.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("Publication failed."));
            }
            var keys = new[] { match.Player1.Id, match.Player2.Id }.SelectMany(player =>
                new[] { CancellationTokenCategory.Turn, CancellationTokenCategory.Disconnect }.Select(category =>
                    new CancellationTokenKey { MatchId = match.Id, PlayerId = player, Category = category })).ToArray();
            var timers = keys.Select(_ => new CancellationTokenSource()).ToArray();
            try
            {
                for (var index = 0; index < keys.Length; index++)
                {
                    _cancellationTokenService.Store(keys[index], timers[index]);
                }

                // Act
                var operation = fixture.Hub.ResignMatchAsync(match.Id.ToString());
                if (failure == "publication-error")
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => operation);
                }
                else
                {
                    await operation;
                }

                // Assert
                Assert.Null(_matchRepo.Get(match.Id));
                Assert.Null(_playerConnRepo.Get(match.Player1.Id));
                Assert.Equal(botOpponent, _playerConnRepo.Get(match.Player2.Id) != null);
                Assert.All(timers, timer => Assert.True(timer.IsCancellationRequested));
                Assert.All(keys, key => Assert.False(_cancellationTokenService.TryGet(key, out _)));
                var groupName = $"match_{match.Id}";
                groups.Verify(group => group.RemoveFromGroupAsync(match.Player1.ConnectionId, groupName, It.IsAny<CancellationToken>()), Times.Once);
                groups.Verify(group => group.RemoveFromGroupAsync(match.Player2.ConnectionId, groupName, It.IsAny<CancellationToken>()),
                    botOpponent ? Times.Never() : Times.Once());
                await using var nextLease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Null(nextLease.Get());
            }
            finally
            {
                foreach (var timer in timers)
                {
                    timer.Dispose();
                }
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MatchHubCommitsWinningMoveBeforeResultPublication(bool concludesMatch)
        {
            var fixture = await CreatePersistenceFixture(type: concludesMatch ? MatchType.CashGame : MatchType.SevenPointGame);
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            var game = fixture.Session.GetGameSession(fixture.Session.GameRound)!;
            var fields = new int[24];
            fields[23] = -1;
            fields[0] = 1;
            game.BoardModel.SetFields(fields);
            game.BoardModel.BearOffChecker(true, 14);
            game.BoardModel.BearOffChecker(false, 14);
            game.SetDiceRolls([1, 2], true);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var move = game.GetLegalMoveSequences(true).First().Moves.First();
            IMatchSessionModel? published = null;
            _workQueueService.Setup(service => service.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<GameRecordContracts, CancellationToken>((records, _) => published = _matchRepo.Get(records.Player1.MatchId))
                .Returns(Task.CompletedTask);

            await fixture.Hub.MoveAsync(fixture.Session.Id.ToString(), move.From, move.To);

            Assert.NotNull(published);
            Assert.Equal(GamePhase.GameOver, published.GetGameSession(published.GameRound)!.Phase);
            Assert.Equal(fixture.Session.Player1.Id, published.GetGameSession(published.GameRound)!.Result.WinnerId);
            Assert.Equal(1, published.Player1.Points);
            Assert.Equal(concludesMatch, published.IsMatchOver());
            Assert.Equal(concludesMatch, _matchRepo.Get(fixture.Session.Id) == null);
        }

        [Theory]
        [InlineData(MatchModus.Bot)]
        [InlineData(MatchModus.Ranked)]
        public async Task MatchHubCommitsBotDoubleOfferBeforeNotification(MatchModus modus)
        {
            var bot = new Mock<IBotService>();
            bot.Setup(service => service.ShouldOfferDouble(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            var fixture = await CreatePersistenceFixture(modus: modus, botService: bot.Object, botOpponent: true);
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            var game = fixture.Session.GetGameSession(fixture.Session.GameRound)!;
            game.SetDiceRolls([2, 1], true);
            foreach (var move in game.GetLegalMoveSequences(true).First().Moves.ToArray())
            {
                fixture.Session.MoveCheckers(fixture.Session.Player1.Id, move.From, move.To);
            }
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var notifications = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.DoubleOfferedEvent);

            await fixture.Hub.EndTurnAsync(fixture.Session.Id.ToString());

            Assert.NotEmpty(notifications);
            Assert.All(notifications, match =>
            {
                Assert.True(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(match).IsDoubleOfferPending);
                Assert.Equal(match.Player1.Id, match.GetGameSession(match.GameRound)!.ActivePlayer);
            });
            Assert.True(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(_matchRepo.Get(fixture.Session.Id)).IsDoubleOfferPending);
            bot.Verify(service => service.ShouldOfferDouble(It.IsAny<IMatchSessionModel>(), _player2Id, It.IsAny<CancellationToken>()), Times.Once);
            bot.Verify(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(MatchModus.Bot, false)]
        [InlineData(MatchModus.Ranked, false)]
        [InlineData(MatchModus.Bot, true)]
        [InlineData(MatchModus.Ranked, true)]
        public async Task MatchHubBotFallbackCompletesTurnAfterServiceFailure(MatchModus modus, bool failsImmediately)
        {
            // Arrange
            var bot = new Mock<IBotService>();
            var requests = 0;
            IMatchSessionModel? expected = null;
            bot.Setup(service => service.ShouldOfferDouble(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("Cube service unavailable."));
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((IMatchSessionModel match, Guid playerId, CancellationToken _) =>
                {
                    if (++requests > 1 || failsImmediately)
                    {
                        return Task.FromException<MoveSequenceModel>(new InvalidOperationException("Bot service unavailable."));
                    }
                    var move = match.GetGameSession(match.GameRound)!.GetLegalMoveSequences(false).First().Moves.First();
                    expected = (IMatchSessionModel)match.Clone();
                    expected.MoveCheckers(playerId, move.From, move.To);
                    return Task.FromResult(new MoveSequenceModel { Moves = [move] });
                });
            var fixture = await CreatePersistenceFixture(modus: modus, botService: bot.Object, botOpponent: true);
            await using var setupLease = await _matchRepo.AcquireStateAsync(fixture.Session.Id, TestContext.Current.CancellationToken);
            fixture.Session = setupLease.Get()!;
            var game = fixture.Session.GetGameSession(fixture.Session.GameRound)!;
            game.SetDiceRolls([2, 1], true);
            foreach (var move in game.GetLegalMoveSequences(true).First().Moves.ToArray())
            {
                fixture.Session.MoveCheckers(fixture.Session.Player1.Id, move.From, move.To);
            }
            var dice = new Mock<IDiceService>();
            dice.Setup(service => service.Roll(It.IsAny<int>(), It.IsAny<int>())).Returns([2, 1]);
            game.InjectDiceServiceMock(dice.Object);
            Assert.True(setupLease.Commit());
            await setupLease.DisposeAsync();
            var notifications = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStateEvent);

            // Act
            await fixture.Hub.EndTurnAsync(fixture.Session.Id.ToString());

            // Assert: preserve the successfully committed partial move, then finish with unused dice.
            Assert.Equal(failsImmediately ? 1 : 2, requests);
            if (!failsImmediately)
            {
                Assert.NotNull(expected);
                var partial = Assert.Single(notifications, match =>
                    match.GetGameSession(match.GameRound)!.DiceRolls.Count(roll => roll.Used) == 1);
                Assert.Equal(expected.GetGameSession(expected.GameRound)!.BoardModel,
                    partial.GetGameSession(partial.GameRound)!.BoardModel);
            }
            var completedTurn = Assert.Single(notifications, match =>
                match.GetGameSession(match.GameRound)!.DiceRolls.Count(roll => roll.Used) == 2);
            Assert.Equal(GamePhase.WaitingForEndTurn, completedTurn.GetGameSession(completedTurn.GameRound)!.Phase);
            var stored = _matchRepo.Get(fixture.Session.Id)!;
            var storedGame = stored.GetGameSession(stored.GameRound)!;
            Assert.Equal(GamePhase.WaitingForRoll, storedGame.Phase);
            Assert.Equal(stored.Player1.Id, storedGame.ActivePlayer);
            Assert.Equal(completedTurn.GetGameSession(completedTurn.GameRound)!.BoardModel, storedGame.BoardModel);
            Assert.False(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(stored).IsDoubleOfferPending);
            if (modus == MatchModus.Ranked)
            {
                Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
                {
                    MatchId = stored.Id, PlayerId = stored.Player1.Id, Category = CancellationTokenCategory.Turn
                }, out _));
            }
            fixture.Client.Verify(value => value.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            await fixture.Hub.ResignMatchAsync(stored.Id.ToString());
        }

        [Theory]
        [InlineData("valid")]
        [InlineData("null")]
        [InlineData("empty")]
        [InlineData("illegal")]
        [InlineData("illegal after first move")]
        public async Task MatchHubBotPlaysResponseOrFinishesWithLocalMoves(string response)
        {
            // Arrange
            var bot = new Mock<IBotService>();
            var requests = 0;
            IMatchSessionModel? expected = null;
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((IMatchSessionModel match, Guid botId, CancellationToken _) =>
                {
                    if (++requests != 1)
                    {
                        throw new InvalidOperationException("Unexpected repeated evaluation.");
                    }
                    var game = match.GetGameSession(match.GameRound)!;
                    var illegal = new MoveModel(-999, -998);
                    var selected = game.GetLegalMoveSequences(false).Last();
                    if (response is "valid" or "illegal after first move")
                    {
                        expected = (IMatchSessionModel)match.Clone();
                        expected.MoveCheckers(botId, selected.Moves[0].From, selected.Moves[0].To);
                    }
                    return Task.FromResult<MoveSequenceModel>(response switch
                    {
                        "valid" => selected,
                        "null" => null!,
                        "empty" => new(),
                        "illegal" => new() { Moves = [illegal] },
                        _ => new() { Moves = [selected.Moves[0], illegal] }
                    });
                });
            var fixture = await CreateActiveBotTurnFixture(bot.Object);
            var snapshots = new List<IMatchSessionModel>();
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Client.Setup(client => client.SendCoreAsync(ServerEventTypes.GameStateEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Callback(() =>
                {
                    var stored = _matchRepo.Get(fixture.Session.Id)!;
                    snapshots.Add(stored);
                    if (stored.GetGameSession(1)!.ActivePlayer == stored.Player1.Id)
                    {
                        completed.TrySetResult();
                    }
                })
                .Returns(Task.CompletedTask);

            // Act
            await fixture.Hub.OnConnectedAsync();
            var key = BotRecoveryKey(fixture.Session);
            if (response is "illegal" or "illegal after first move")
            {
                Assert.True(_cancellationTokenService.TryGet(key, out _));
                Assert.Equal(response == "illegal" ? 0 : 1, snapshots.Count);
                _deadlineClock.SetUtcNow(_deadlineClock.GetUtcNow() + BotTurnRecoveryService.RecoveryDelay);
                _deadlineClock.FireDueTimers();
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }

            // Assert
            Assert.False(_cancellationTokenService.TryGet(key, out _));
            Assert.Equal(1, requests);
            Assert.Equal(3, snapshots.Count);
            var partialGame = snapshots[0].GetGameSession(1)!;
            Assert.Single(partialGame.DiceRolls, roll => roll.Used);
            Assert.Equal(2, snapshots[1].GetGameSession(1)!.DiceRolls.Count(roll => roll.Used));
            Assert.Equal(fixture.Session.Player1.Id, snapshots[2].GetGameSession(1)!.ActivePlayer);
            if (expected != null)
            {
                Assert.Equal(expected.GetGameSession(1)!.BoardModel, partialGame.BoardModel);
            }
            fixture.Client.Verify(client => client.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            _cancellationTokenService.CancelForMatch(fixture.Session.Id, CancellationTokenCategory.Turn);
        }

        [Fact]
        public async Task MatchHubBotEndsBlockedTurnWithoutEvaluation()
        {
            // Arrange
            var bot = new Mock<IBotService>();
            var fixture = await CreateActiveBotTurnFixture(bot.Object, game => game.BoardModel.SetFields(BoardMocks.BlackCannotMoveWithRoll));
            Assert.Equal(GamePhase.WaitingForEndTurn, fixture.Session.GetGameSession(1)!.Phase);

            // Act
            await fixture.Hub.OnConnectedAsync();

            // Assert
            bot.Verify(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Equal(fixture.Session.Player1.Id, _matchRepo.Get(fixture.Session.Id)!.GetGameSession(1)!.ActivePlayer);
            _cancellationTokenService.CancelForMatch(fixture.Session.Id, CancellationTokenCategory.Turn);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MatchHubStopsAtWinningBotMoveAndPublishesOnce(bool failBoardSend)
        {
            // Arrange
            var bot = new Mock<IBotService>();
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((IMatchSessionModel match, Guid _, CancellationToken _) =>
                    Task.FromResult(new MoveSequenceModel
                    {
                        Moves = [match.GetGameSession(1)!.GetLegalMoveSequences(false).First().Moves[0], new(-999, -998)]
                    }));
            var fixture = await CreateActiveBotTurnFixture(bot.Object, game =>
            {
                var fields = new int[24];
                fields[23] = -1;
                fields[0] = 1;
                game.BoardModel.SetFields(fields);
                game.BoardModel.BearOffChecker(true, 14);
                game.BoardModel.BearOffChecker(false, 14);
            }, MatchType.CashGame);
            var boards = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.GameStateEvent, failBoardSend);

            // Act
            await fixture.Hub.OnConnectedAsync();

            // Assert
            var terminal = Assert.Single(boards).GetGameSession(1)!;
            Assert.Equal(GamePhase.GameOver, terminal.Phase);
            Assert.Equal(fixture.Session.Player2.Id, terminal.Result.WinnerId);
            Assert.Null(_matchRepo.Get(fixture.Session.Id));
            Assert.False(_cancellationTokenService.TryGet(BotRecoveryKey(fixture.Session), out _));
            _workQueueService.Verify(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(queue => queue.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(queue => queue.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            bot.Verify(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MatchHubBotRecoveryUsesCommittedProgressOrClosesWithoutForfeit(bool failRecovery)
        {
            // Arrange
            var bot = new Mock<IBotService>();
            bot.Setup(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IMatchSessionModel match, Guid _, CancellationToken _) => match.GetGameSession(1)!.GetLegalMoveSequences(false).First());
            var fixture = await CreateActiveBotTurnFixture(bot.Object);
            var matchId = fixture.Session.Id;
            var key = BotRecoveryKey(fixture.Session);
            var committed = new List<IMatchSessionModel>();
            var errors = new List<string>();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Client.Setup(client => client.SendCoreAsync(ServerEventTypes.GameStateEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    var match = _matchRepo.Get(matchId)!;
                    committed.Add(match);
                    if (committed.Count == 1 || failRecovery)
                    {
                        return Task.FromException(new InvalidOperationException("Game state delivery failed."));
                    }
                    if (match.GetGameSession(1)!.ActivePlayer == match.Player1.Id)
                    {
                        finished.TrySetResult();
                    }
                    return Task.CompletedTask;
                });
            fixture.Client.Setup(client => client.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, object[], CancellationToken>((_, arguments, _) =>
                    errors.Add(Assert.IsType<EventResponseContract<EventErrorPayload>>(arguments[0]).Payload.Code))
                .Returns(Task.CompletedTask);
            fixture.Client.Setup(client => client.SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Callback(() => finished.TrySetResult())
                .Returns(Task.CompletedTask);

            // Act
            await fixture.Hub.OnConnectedAsync();
            Assert.True(_cancellationTokenService.TryGet(key, out _));
            var interrupted = Assert.Single(committed);
            var interruptedGame = interrupted.GetGameSession(1)!;
            Assert.Single(interruptedGame.DiceRolls, roll => roll.Used);
            var next = interruptedGame.GetLegalMoveSequences(false).First().Moves[0];
            interrupted.MoveCheckers(interrupted.Player2.Id, next.From, next.To);
            fixture.Hub.Dispose();
            _deadlineClock.SetUtcNow(_deadlineClock.GetUtcNow() + BotTurnRecoveryService.RecoveryDelay);
            _deadlineClock.FireDueTimers();
            var testCancellation = TestContext.Current.CancellationToken;
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), testCancellation);
            await using var lease = await _matchRepo.AcquireStateAsync(matchId, testCancellation);

            // Assert
            Assert.False(_cancellationTokenService.TryGet(key, out _));
            Assert.Equal(interruptedGame.BoardModel, committed[1].GetGameSession(1)!.BoardModel);
            if (failRecovery)
            {
                Assert.Equal(2, committed.Count);
                Assert.Equal("BOT_RECOVERY_FAILED", Assert.Single(errors));
                Assert.Null(lease.Get());
                Assert.Null(_playerConnRepo.Get(fixture.Session.Player1.Id));
            }
            else
            {
                Assert.Equal(3, committed.Count);
                Assert.Empty(errors);
                Assert.Equal(fixture.Session.Player1.Id, lease.Get()!.GetGameSession(1)!.ActivePlayer);
                Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
                {
                    MatchId = matchId, PlayerId = fixture.Session.Player1.Id, Category = CancellationTokenCategory.Turn
                }, out _));
                _cancellationTokenService.CancelForMatch(matchId, CancellationTokenCategory.Turn);
            }
            _workQueueService.Verify(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            _workQueueService.Verify(queue => queue.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            _workQueueService.Verify(queue => queue.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            _workQueueService.Verify(queue => queue.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            bot.Verify(service => service.GetNextMovesAsync(It.IsAny<IMatchSessionModel>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task MatchHubBotRecoveryCancelsAndDrainsOnHostStop()
        {
            // Arrange
            var fixture = await CreateActiveBotTurnFixture(new SimpleBotService());
            var matchId = fixture.Session.Id;
            var snapshots = CaptureStoredSessions(fixture.Client, matchId, ServerEventTypes.GameStateEvent, failSend: true);
            await fixture.Hub.OnConnectedAsync();
            Assert.True(_cancellationTokenService.TryGet(BotRecoveryKey(fixture.Session), out _));
            var testCancellation = TestContext.Current.CancellationToken;
            await using var lease = await _matchRepo.AcquireStateAsync(matchId, testCancellation);
            _deadlineClock.SetUtcNow(_deadlineClock.GetUtcNow() + BotTurnRecoveryService.RecoveryDelay);
            _deadlineClock.FireDueTimers();

            // Act: shutdown must drain even while the match lease is held.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await _botRecovery.StopAsync(timeout.Token);

            // Assert
            Assert.Single(snapshots);
            Assert.False(_cancellationTokenService.TryGet(BotRecoveryKey(fixture.Session), out _));
            Assert.Equal(fixture.Session.Player2.Id, lease.Get()!.GetGameSession(1)!.ActivePlayer);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MatchHubCommitsDoubleOfferBeforeNotification(bool failSend)
        {
            // Arrange
            var fixture = await CreatePersistenceFixture();
            var notifications = CaptureStoredSessions(fixture.Client, fixture.Session.Id, ServerEventTypes.DoubleOfferedEvent, failSend);

            // Act
            await fixture.Hub.OfferDoubleAsync(fixture.Session.Id.ToString());

            // Assert
            Assert.NotEmpty(notifications);
            Assert.All(notifications, match =>
            {
                Assert.True(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(match).IsDoubleOfferPending);
                Assert.Equal(match.Player2.Id, match.GetGameSession(match.GameRound)!.ActivePlayer);
            });
            Assert.True(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(_matchRepo.Get(fixture.Session.Id)).IsDoubleOfferPending);
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = fixture.Session.Id, PlayerId = _player2Id, Category = CancellationTokenCategory.Turn
            }, out _));
        }

        [Fact]
        public async Task FailedDoubleAcceptedNotificationKeepsOfferingPlayersDeadline()
        {
            // Arrange
            var fixture = await CreatePersistenceFixture();
            var matchId = fixture.Session.Id;
            await fixture.Hub.OfferDoubleAsync(matchId.ToString());
            fixture.Hub.Context = new HubCallerContextStub("player2");
            var notifications = CaptureStoredSessions(fixture.Client, matchId, ServerEventTypes.DoubleAcceptedEvent, failSend: true);

            // Act
            await fixture.Hub.AcceptDoubleAsync(matchId.ToString());

            // Assert
            var committed = Assert.Single(notifications);
            Assert.False(Assert.IsAssignableFrom<IDoubleCubeMatchSession>(committed).IsDoubleOfferPending);
            Assert.True(_cancellationTokenService.TryGet(new CancellationTokenKey
            {
                MatchId = matchId, PlayerId = _player1Id, Category = CancellationTokenCategory.Turn
            }, out _));
        }

        [Fact]
        public async Task BotDecliningMatchEndingDoubleCompletesWithoutCommandError()
        {
            // Arrange
            var bot = new Mock<IBotService>();
            bot.Setup(service => service.ShouldTakeDouble(It.IsAny<IMatchSessionModel>(), _player2Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);
            var fixture = await CreatePersistenceFixture(modus: MatchModus.Bot, botService: bot.Object, type: MatchType.CashGame);

            // Act
            await fixture.Hub.OfferDoubleAsync(fixture.Session.Id.ToString());

            // Assert
            Assert.Null(_matchRepo.Get(fixture.Session.Id));
            fixture.Client.Verify(client => client.SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            fixture.Client.Verify(client => client.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubReturnsEndTurnCommandIfNoLegalMovesReturned(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var matchIdStr = matchSession.Id.ToString();

            await using var setupLease = await _matchRepo.AcquireStateAsync(matchSession.Id, TestContext.Current.CancellationToken);
            matchSession = setupLease.Get()!;
            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            if (gameSession.ActivePlayer == _player1Id)
            {
                // player 1 plays with white checkers
                gameSession.BoardModel.SetFields(BoardMocks.WhiteCannotMoveWithRoll);
                // we need to clear the dice rolls from the match hub start and its initial roll
                gameSession.DiceRolls.Clear();
                setupLease.Commit();
                await setupLease.DisposeAsync();
                await hub1.RollAsync(matchIdStr);
                matchSession = _matchRepo.Get(matchSession.Id);
                Assert.NotNull(matchSession);
                gameSession = matchSession.GetGameSession(matchSession.GameRound);
                Assert.NotNull(gameSession);
                Assert.Equal(GamePhase.WaitingForEndTurn, gameSession.Phase);
                var gameState = matchSession.GetGameState(_player1Id);
                Assert.Contains(ServerCommands.EndTurnCommand, gameState.AllowedCommands);
            }
            else if (gameSession.ActivePlayer == _player2Id)
            {
                // player 2 plays with black checkers
                gameSession.BoardModel.SetFields(BoardMocks.BlackCannotMoveWithRoll);
                // we need to clear the dice rolls from the match hub start and its initial roll
                gameSession.DiceRolls.Clear();
                setupLease.Commit();
                await setupLease.DisposeAsync();
                await hub2.RollAsync(matchIdStr);
                matchSession = _matchRepo.Get(matchSession.Id);
                Assert.NotNull(matchSession);
                gameSession = matchSession.GetGameSession(matchSession.GameRound);
                Assert.NotNull(gameSession);
                Assert.Equal(GamePhase.WaitingForEndTurn, gameSession.Phase);
                var gameState = matchSession.GetGameState(_player2Id);
                Assert.Contains(ServerCommands.EndTurnCommand, gameState.AllowedCommands);
            }
        }

        private IGameSessionModel GetGameSession(Guid matchId)
        {
            var matchSession = _matchRepo.Get(matchId);
            Assert.NotNull(matchSession);
            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);
            return gameSession;
        }

        private IMatchSessionModel GetMatchSession(Guid matchId)
        {
            var matchSession = _matchRepo.Get(matchId);
            if (matchSession == null)
            {
                Assert.True(_completedMatches.TryGetValue(matchId, out matchSession), "Match disappeared before its result was queued.");
            }
            Assert.NotNull(matchSession);
            return matchSession;
        }

        private IDoubleCubeMatchSession GetDoubleCubeMatchSession(Guid matchId)
        {
            var matchSession = _matchRepo.Get(matchId);
            var cubeSession = matchSession as IDoubleCubeMatchSession;
            return cubeSession!;
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerCanOfferAndAcceptDoublingCube(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var mockClients = result.Item4;
            var matchIdStr = matchSession.Id.ToString();
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;

            var cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
            Assert.NotNull(cubeSession);

            var gameSession = GetGameSession(matchSession.Id);
            Assert.NotNull(gameSession);
            // the game setup with the hub already includes an initial roll, so we need to move it first
            var firstMs = gameSession.GetLegalMoveSequences(gameSession.ActivePlayer == matchSession.Player1.Id).First();

            if (gameSession.ActivePlayer == _player1Id)
            {
                // we need to player the opening dices first
                foreach (var move in firstMs.Moves)
                {
                    await hub1.MoveAsync(matchIdStr, move.From, move.To);
                }
                await hub1.EndTurnAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
                Assert.True(cubeSession.CanOfferDouble(_player2Id));
                await hub2.OfferDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                // player1 gets double offered event without allowed commands
                mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                // player2 gets double offered event with accept/decline as allowed commands
                mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                Assert.True(cubeSession.IsDoubleOfferPending);
                await hub1.AcceptDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
            }
            else if (gameSession.ActivePlayer == _player2Id)
            {
                // we need to player the opening dices first
                foreach (var move in firstMs.Moves)
                {
                    var invertedMove = BoardBroker.InvertFromToMove(gameSession.Modus, move.From, move.To);
                    await hub2.MoveAsync(matchIdStr, invertedMove.Item1, invertedMove.Item2);
                }
                await hub2.EndTurnAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
                Assert.True(cubeSession.CanOfferDouble(_player1Id));
                await hub1.OfferDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                // player1 gets double offered event without allowed commands
                mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                // player2 gets double offered event with accept/decline as allowed commands
                mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                Assert.True(cubeSession.IsDoubleOfferPending);
                await hub2.AcceptDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
            }

            Assert.Equal(2, cubeSession.GetDoublingCubeValue());
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerCanOfferAndDeclineDoublingCube(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var mockClients = result.Item4;
            var matchIdStr = matchSession.Id.ToString();
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;

            var cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
            Assert.NotNull(cubeSession);

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            // the game setup with the hub already includes an initial roll, so we need to move it first
            var firstMs = gameSession.GetLegalMoveSequences(gameSession.ActivePlayer == matchSession.Player1.Id).First();

            if (gameSession.ActivePlayer == _player1Id)
            {
                // we need to player the opening dices first
                foreach (var move in firstMs.Moves)
                {
                    await hub1.MoveAsync(matchIdStr, move.From, move.To);
                }
                await hub1.EndTurnAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
                Assert.True(cubeSession.CanOfferDouble(_player2Id));
                await hub2.OfferDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                // player1 gets double offered event without allowed commands
                mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                // player2 gets double offered event with accept/decline as allowed commands
                mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                Assert.True(cubeSession.IsDoubleOfferPending);
                await hub1.DeclineDoubleAsync(matchIdStr);
            }
            else if (gameSession.ActivePlayer == _player2Id)
            {
                // we need to player the opening dices first
                foreach (var move in firstMs.Moves)
                {
                    var invertedMove = BoardBroker.InvertFromToMove(gameSession.Modus, move.From, move.To);
                    await hub2.MoveAsync(matchIdStr, invertedMove.Item1, invertedMove.Item2);
                }
                await hub2.EndTurnAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                Assert.False(cubeSession.IsDoubleOfferPending);
                Assert.True(cubeSession.CanOfferDouble(_player1Id));
                await hub1.OfferDoubleAsync(matchIdStr);

                cubeSession = GetDoubleCubeMatchSession(matchSession.Id);
                Assert.NotNull(cubeSession);

                // player1 gets double offered event without allowed commands
                mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                // player2 gets double offered event with accept/decline as allowed commands
                mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.DoubleOfferedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
                Assert.True(cubeSession.IsDoubleOfferPending);
                await hub2.DeclineDoubleAsync(matchIdStr);
            }

            matchSession = GetMatchSession(matchSession.Id);
            cubeSession = Assert.IsAssignableFrom<IDoubleCubeMatchSession>(matchSession);
            var declinedGameSession = matchSession.GetGameSession(1);
            Assert.NotNull(declinedGameSession);
            Assert.Equal(GamePhase.GameOver, declinedGameSession.Phase);
            Assert.Equal(GameResult.DoubleDeclined, declinedGameSession.Result.WinnerResult);
            Assert.Equal(GameResult.LostDoubleDeclined, declinedGameSession.Result.LoserResult);
            Assert.Equal(1, declinedGameSession.Result.Points);
            Assert.Equal(1, cubeSession.GetDoublingCubeValue());
            Assert.False(cubeSession.IsDoubleOfferPending);
            Assert.Equal(type == MatchType.CashGame, matchSession.IsMatchOver());
            Assert.Equal(type == MatchType.CashGame, _matchRepo.Get(matchSession.Id) == null);
            _workQueueService.Verify(c => c.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerResignMatch(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var mockClients = result.Item4;
            var groupName = result.groupName;
            var matchIdStr = matchSession.Id.ToString();
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            var activeHub = gameSession.ActivePlayer == _player1Id ? hub1 : hub2;
            await activeHub.ResignMatchAsync(matchIdStr);
            matchSession = GetMatchSession(matchSession.Id);

            Assert.True(matchSession.IsMatchOver());
            Assert.Null(_matchRepo.Get(matchSession.Id));
            Assert.False(matchSession.CanStartNextGame());
            Assert.True(matchSession.GetGameSessions().All(gs => gs == null || gs.Result.WinnerResult == GameResult.Resign));
            Assert.True(matchSession.GetGameSessions().All(gs => gs == null || gs.Result.LoserResult == GameResult.LostResign));
            var playedSessions = matchSession.GetGameSessions().Where(gs => gs != null).ToList();
            if (type == MatchType.CashGame)
            {
                if (variant == MatchVariant.Tavli)
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 3);
                }
                else
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 1);
                }
            }
            else
            {
                Assert.Contains(playedSessions, gs => gs?.Phase == GamePhase.GameOver);
            }

            Assert.True(matchSession.Player2.Points > 0 || matchSession.Player1.Points > 0);
            Assert.True(matchSession.Player2.Points >= type.GetMaxPoints() || matchSession.Player1.Points >= type.GetMaxPoints());
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(c => c.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(c => c.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            _workQueueService.Verify(c => c.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            if (modus == MatchModus.Ranked)
            {
                _workQueueService.Verify(c => c.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            }
        }

        [Fact]
        public async Task MatchHubConcludesMatchWhenTurnExpiresBeforeNextGameStarts()
        {
            var result = await SetupPlayerVsPlayerMatchSession(
                MatchVariant.Tavli,
                MatchModus.Normal,
                MatchType.CashGame,
                _player1Id,
                _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var mockClients = result.Item4;
            var groupName = result.groupName;
            var matchIdStr = matchSession.Id.ToString();
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;
            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            IMatchSessionModel? concludedMatch = null;
            _workQueueService
                .Setup(service => service.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback<MatchRecordContracts, CancellationToken>((records, _) => concludedMatch = _matchRepo.Get(records.Player1.Id))
                .ThrowsAsync(new InvalidOperationException("match result queue unavailable"));

            await hub1.ResignGameAsync(matchIdStr);

            matchSession = _matchRepo.Get(matchSession.Id)!;
            gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
            Assert.Equal(GamePhase.GameOver, gameSession.Phase);
            Assert.False(matchSession.IsMatchOver());

            await InvokeTurnTimeoutAsync(hub1, matchSession.Id, matchSession.Player1.Id);

            Assert.NotNull(concludedMatch);
            matchSession = concludedMatch;
            Assert.Equal(3, matchSession.GameRound);
            Assert.NotNull(matchSession.EndedAt);
            Assert.All(matchSession.GetGameSessions(), game =>
            {
                Assert.NotNull(game);
                Assert.Equal(GamePhase.GameOver, game.Phase);
            });
            Assert.Null(_matchRepo.Get(matchSession.Id));
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            _workQueueService.Verify(c => c.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerResignGameMatch(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var mockClients = result.Item4;
            var groupName = result.groupName;
            var matchIdStr = matchSession.Id.ToString();
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            var rounds = 0;
            do
            {
                Assert.True(++rounds <= 100, "Match did not finish within 100 resigned games.");
                gameSession = matchSession.GetGameSession(matchSession.GameRound);
                Assert.NotNull(gameSession);

                if (gameSession.ActivePlayer == _player1Id)
                {
                    await hub1.ResignGameAsync(matchIdStr);
                }
                else if (gameSession.ActivePlayer == _player2Id)
                {
                    await hub2.ResignGameAsync(matchIdStr);
                }

                matchSession = GetMatchSession(matchSession.Id);
                if (!matchSession.IsMatchOver())
                {
                    await hub1.StartGameAsync(matchIdStr);
                    await hub2.StartGameAsync(matchIdStr);
                    matchSession = GetMatchSession(matchSession.Id);
                }
            }
            while (!matchSession.IsMatchOver());

            Assert.True(matchSession.IsMatchOver());
            Assert.False(matchSession.CanStartNextGame());
            Assert.True(matchSession.GetGameSessions().Where(gs => gs != null).All(gs => gs?.Result.WinnerResult == GameResult.Resign));
            Assert.True(matchSession.GetGameSessions().Where(gs => gs != null).All(gs => gs?.Result.LoserResult == GameResult.LostResign));
            var playedSessions = matchSession.GetGameSessions().Where(gs => gs != null).ToList();
            var multiplier = 1;
            if (type == MatchType.CashGame)
            {
                if (variant == MatchVariant.Tavli)
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 3);
                }
                else
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 1);
                }
            }
            else
            {
                Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) >= 2);
                multiplier = 2;
            }

            Assert.True(matchSession.Player2.Points > 0 || matchSession.Player1.Points > 0);
            Assert.True(matchSession.Player2.Points >= type.GetMaxPoints() || matchSession.Player1.Points >= type.GetMaxPoints());
            var gameEndedCount = (playedSessions.Count - 1) * multiplier;
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), gameEndedCount == 0 ? Times.Never() : Times.AtLeast(gameEndedCount));
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), gameEndedCount == 0 ? Times.Never() : Times.AtLeast(gameEndedCount));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(c => c.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Exactly(playedSessions.Count));
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerMatch(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var mockClients = result.Item4;
            var groupName = result.groupName;
            var matchIdStr = matchSession.Id.ToString();
            Assert.NotNull(matchIdStr);
            var player1ConnectionId = matchSession.Player1.ConnectionId;
            var player2ConnectionId = matchSession.Player2.ConnectionId;

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            var turns = 0;
            do
            {
                Assert.True(++turns <= 10000, "Match did not finish within 10000 turns.");
                gameSession = matchSession.GetGameSession(matchSession.GameRound);
                Assert.NotNull(gameSession);

                if (gameSession.ActivePlayer == _player1Id)
                {
                    matchSession = await ExecutePlayerTurnAsync(matchSession, hub1, hub2);
                }
                else if (gameSession.ActivePlayer == _player2Id)
                {
                    matchSession = await ExecutePlayerTurnAsync(matchSession, hub2, hub1);
                }
            }
            while (!matchSession.IsMatchOver());

            Assert.True(matchSession.IsMatchOver());
            Assert.False(matchSession.CanStartNextGame());
            var playedSessions = matchSession.GetGameSessions().Where(gs => gs != null).ToList();
            var multiplier = 1;
            if (type == MatchType.CashGame)
            {
                if (variant == MatchVariant.Tavli)
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 3);
                }
                else
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 1);
                }
            }
            else
            {
                Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) >= 2);
                multiplier = 2;
            }

            Assert.True(matchSession.Player2.Points > 0 || matchSession.Player1.Points > 0);
            Assert.True(matchSession.Player2.Points >= type.GetMaxPoints() || matchSession.Player1.Points >= type.GetMaxPoints());
            var gameEndedCount = (playedSessions.Count - 1) * multiplier;
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), gameEndedCount == 0 ? Times.Never() : Times.AtLeast(gameEndedCount));
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeast(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), gameEndedCount == 0 ? Times.Never() : Times.AtLeast(gameEndedCount));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeast(2));
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce());
            _workQueueService.Verify(c => c.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Exactly(playedSessions.Count));
            _workQueueService.Verify(c => c.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            _workQueueService.Verify(c => c.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            if (modus == MatchModus.Ranked)
            {
                _workQueueService.Verify(c => c.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            }
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsBotMatch(MatchVariant variant, MatchType type)
        {
            var queueKey = new QueueKey(variant, MatchModus.Bot, type, BotLevel.Hard);
            var playerId = Guid.NewGuid();
            var matchId = await CreatePlayerVsBotMatchLobbyAsync(queueKey, playerId);
            var matchIdStr = matchId.ToString();

            var matchService = GetService(MatchModus.Bot);
            Assert.True(matchService.TryFindMatchLobby(matchId, out var lobby));
            Assert.NotNull(lobby);
            var groupName = lobby.GroupName;

            var mockClients = new Mock<IHubCallerClients>();
            var mockGroup = new Mock<IClientProxy>();
            var hub = new MatchLobbyHub(BuildServiceProvider(matchService, botService: new SimpleBotService(), clients: mockClients.Object));
            hub.Clients = mockClients.Object;
            hub.Context = new HubCallerContextStub("human-" + Guid.NewGuid());
            hub.Groups = new Mock<IGroupManager>().Object;
            mockClients.Setup(c => c.Group(groupName)).Returns(mockGroup.Object);
            mockClients.Setup(mc => mc.Client(It.IsAny<string>())).Returns(new Mock<ISingleClientProxy>().Object);
            mockClients.Setup(mc => mc.Caller).Returns(new Mock<ISingleClientProxy>().Object);

            await hub.JoinMatchAsync(matchId.ToString(), playerId.ToString());

            var matchSession = _matchRepo.Get(matchId);
            Assert.NotNull(matchSession);

            var playerConnectionId = matchSession.Player1.ConnectionId;
            var botConnectionId = matchSession.Player2.ConnectionId;

            // bot lobby was found
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.MatchLobbyFoundEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            // player receives event with roll command
            mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.MatchWaitingForStartEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            // bot player does not receive start game event
            mockClients.Verify(c => c.Client(botConnectionId).SendCoreAsync(ServerEventTypes.MatchWaitingForStartEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            // bot lobby is always instantly ready
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.MatchWaitingForStartEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);

            var startingRolls = 0;
            do
            {
                Assert.True(++startingRolls <= 100, "Starting rolls remained tied after 100 attempts.");
                await hub.StartMatchAsync(matchIdStr);
                matchSession = GetMatchSession(matchId);
            }
            while (matchSession.Player1.StartDiceRoll == matchSession.Player2.StartDiceRoll);

            // if player won starting roll
            if (matchSession.Player1.StartDiceRoll > matchSession.Player2.StartDiceRoll)
            {
                mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
                mockClients.Verify(c => c.Client(botConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
                mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
                mockClients.Verify(c => c.Client(botConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            }
            // if bot won starting roll
            else
            {
                mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.GameStateEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
                mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
                mockClients.Verify(c => c.Client(botConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
                mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
                mockClients.Verify(c => c.Client(botConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
            }

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            var turns = 0;
            do
            {
                Assert.True(++turns <= 10000, "Bot match did not finish within 10000 turns.");
                if (gameSession.Phase == GamePhase.GameOver)
                {
                    await hub.StartGameAsync(matchIdStr);
                    matchSession = GetMatchSession(matchId);
                    gameSession = matchSession.GetGameSession(matchSession.GameRound);
                    Assert.NotNull(gameSession);
                }

                // bot offered a double
                if (matchSession is IDoubleCubeMatchSession { IsDoubleOfferPending: true })
                {
                    await hub.AcceptDoubleAsync(matchIdStr);
                    matchSession = GetMatchSession(matchId);
                    gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
                    if (gameSession.Phase == GamePhase.GameOver)
                    {
                        continue;
                    }
                }

                Assert.Equal(playerId, gameSession.ActivePlayer);
                if (gameSession.Phase == GamePhase.WaitingForRoll)
                {
                    await hub.RollAsync(matchIdStr);
                    matchSession = GetMatchSession(matchId);
                    gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
                }

                var ms = gameSession.GetLegalMoveSequences(gameSession.ActivePlayer == matchSession.Player1.Id).FirstOrDefault();
                if (ms != null)
                {
                    var moves = ms.Moves.ToArray();
                    foreach (var move in moves)
                    {
                        var isWhite = matchSession.Player1.Id == playerId;
                        if (isWhite)
                        {
                            await hub.MoveAsync(matchIdStr, move.From, move.To);
                        }
                        else
                        {
                            var invertedMove = BoardBroker.InvertFromToMove(gameSession.Modus, move.From, move.To);
                            await hub.MoveAsync(matchIdStr, invertedMove.Item1, invertedMove.Item2);
                        }
                        matchSession = GetMatchSession(matchId);
                        gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
                        if (gameSession.Phase == GamePhase.GameOver)
                        {
                            break;
                        }
                    }
                }

                if (gameSession.Phase != GamePhase.GameOver)
                {
                    await hub.EndTurnAsync(matchIdStr);
                    matchSession = GetMatchSession(matchId);
                    gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
                }
            }
            while (!matchSession.IsMatchOver());

            Assert.True(matchSession.IsMatchOver());
            Assert.False(matchSession.CanStartNextGame());
            var playedSessions = matchSession.GetGameSessions().Where(gs => gs != null).ToList();
            if (type == MatchType.CashGame)
            {
                if (variant == MatchVariant.Tavli)
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 3);
                }
                else
                {
                    Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) == 1);
                }
            }
            else
            {
                Assert.True(playedSessions.Count(gs => gs?.Phase == GamePhase.GameOver) >= 2);
            }
            // bot will win every time :: wow the dumb human can win also
            Assert.True(matchSession.Player2.Points > 0 || matchSession.Player1.Points > 0);
            Assert.True(matchSession.Player2.Points >= type.GetMaxPoints() || matchSession.Player1.Points >= type.GetMaxPoints());
            var gameEndedCount = playedSessions.Count - 1;
            mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.GameEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), gameEndedCount == 0 ? Times.Never() : Times.AtLeast(gameEndedCount));
            mockClients.Verify(c => c.Client(playerConnectionId).SendCoreAsync(ServerEventTypes.MatchEndedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.ForceDisconnectEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            _workQueueService.Verify(c => c.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Exactly(playedSessions.Count));
            _workQueueService.Verify(c => c.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            _workQueueService.Verify(c => c.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once());
            _workQueueService.Verify(c => c.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never());
        }

        [Theory]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Normal, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Ranked, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Ranked, MatchType.SevenPointGame)]
        public async Task MatchHubCanPlayPlayerVsPlayerCanUndoMoves(MatchVariant variant, MatchModus modus, MatchType type)
        {
            var result = await SetupPlayerVsPlayerMatchSession(variant, modus, type, _player1Id, _player2Id);
            var matchSession = result.Item1;
            var hub1 = result.Item2;
            var hub2 = result.Item3;
            var matchIdStr = matchSession.Id.ToString();

            var gameSession = matchSession.GetGameSession(matchSession.GameRound);
            Assert.NotNull(gameSession);

            var activeHub = gameSession.ActivePlayer == _player1Id ? hub1 : hub2;
            var isWhite = gameSession.ActivePlayer == matchSession.Player1.Id;
            var moves = gameSession.GetLegalMoveSequences(gameSession.ActivePlayer == matchSession.Player1.Id).First().Moves.ToArray();
            Assert.NotEmpty(moves);

            foreach (var move in moves)
            {
                var positions = isWhite
                    ? (move.From, move.To)
                    : BoardBroker.InvertFromToMove(gameSession.Modus, move.From, move.To);
                await activeHub.MoveAsync(matchIdStr, positions.Item1, positions.Item2);
            }

            Assert.NotEqual(gameSession.BoardModel, GetGameSession(matchSession.Id).BoardModel);
            foreach (var _ in moves)
            {
                await activeHub.UndoMoveAsync(matchIdStr);
            }

            var restoredGame = GetGameSession(matchSession.Id);
            Assert.Equal(gameSession.BoardModel, restoredGame.BoardModel);
            Assert.Equal(GamePhase.Moving, restoredGame.Phase);
            Assert.Equal(gameSession.DiceRolls.Select(roll => (roll.Roll, roll.Used)),
                restoredGame.DiceRolls.Select(roll => (roll.Roll, roll.Used)));
            Assert.Equal(gameSession.BoardModel.History.ToString(), restoredGame.BoardModel.History.ToString());
        }

        private async Task<IMatchSessionModel> ExecutePlayerTurnAsync(IMatchSessionModel matchSession, MatchLobbyHub activeHub, MatchLobbyHub otherHub)
        {
            var matchIdStr = matchSession.Id.ToString();

            if (matchSession is IDoubleCubeMatchSession cubeSession && cubeSession.IsDoubleOfferPending)
            {
                await activeHub.AcceptDoubleAsync(matchIdStr);
                matchSession = GetMatchSession(matchSession.Id);
            }

            var gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
            if (gameSession.Phase == GamePhase.WaitingForRoll)
            {
                await activeHub.RollAsync(matchIdStr);
                matchSession = GetMatchSession(matchSession.Id);
                gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
            }

            var ms = gameSession.GetLegalMoveSequences(gameSession.ActivePlayer == matchSession.Player1.Id).FirstOrDefault();
            if (ms != null)
            {
                var moves = ms.Moves.ToList();
                foreach (var move in moves)
                {
                    var isWhite = matchSession.Player1.Id == gameSession.ActivePlayer;

                    if (gameSession.GameOver(isWhite))
                    {
                        break;
                    }

                    if (isWhite)
                    {
                        await activeHub.MoveAsync(matchIdStr, move.From, move.To);
                    }
                    else
                    {
                        var invertedMove = BoardBroker.InvertFromToMove(gameSession.Modus, move.From, move.To);
                        await activeHub.MoveAsync(matchIdStr, invertedMove.Item1, invertedMove.Item2);
                    }
                    matchSession = GetMatchSession(matchSession.Id);
                    gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
                }
            }

            if (gameSession.Phase != GamePhase.GameOver)
            {
                await activeHub.EndTurnAsync(matchIdStr);
                matchSession = GetMatchSession(matchSession.Id);
                gameSession = matchSession.GetGameSession(matchSession.GameRound)!;
            }
            if (gameSession.Phase == GamePhase.GameOver && !matchSession.IsMatchOver())
            {
                if (gameSession.Result.Equals(GameResultModel.Draw()))
                {
                    Assert.Null(gameSession.Result.WinnerId);
                    Assert.True(gameSession.Result.IsConcluded);
                    Assert.Equal(GameResult.Draw, gameSession.Result.WinnerResult);
                    Assert.Equal(GameResult.Draw, gameSession.Result.LoserResult);
                    Assert.Equal(0, gameSession.Result.Points);
                    Assert.True(gameSession.Result.IsDraw);
                }

                await otherHub.StartGameAsync(matchIdStr);
                await activeHub.StartGameAsync(matchIdStr);
                matchSession = GetMatchSession(matchSession.Id);
            }
            return matchSession;
        }

        private async Task InvokeTurnTimeoutAsync(MatchLobbyHub hub, Guid matchId, Guid playerId)
        {
            await using var lease = await _matchRepo.AcquireStateAsync(matchId);
            var match = lease.Get();
            Assert.NotNull(match);
            var deadline = (await hub.Lifecycle.RegisterTurnDeadlineAsync(match, playerId));
            Assert.NotNull(deadline);
            using var generation = deadline.Token;
            await lease.DisposeAsync();
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);
            await hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task QueuedTurnDeadlineCannotConsumeReplacementForSamePlayer()
        {
            // Arrange
            var (match, hub, _) = await CreatePersistenceFixture();
            var playerId = match.Player1.Id;
            await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var current = lease.Get()!;
            var original = (await hub.Lifecycle.RegisterTurnDeadlineAsync(current, playerId))!;
            using var originalGeneration = original.Token;
            _deadlineClock.SetUtcNow(original.ExpiresAt);

            // Act
            var expiry = hub.Lifecycle.HandleTurnTimeoutAsync(original, TestContext.Current.CancellationToken);
            Assert.False(expiry.IsCompleted);
            var game = current.GetGameSession(current.GameRound)!;
            game.NextTurn(current.Player2.Id);
            game.NextTurn(playerId);
            Assert.True(lease.Commit());
            var replacement = (await hub.Lifecycle.RegisterTurnDeadlineAsync(current, playerId))!;
            using var replacementGeneration = replacement.Token;
            await lease.DisposeAsync();
            await expiry;

            // Assert
            Assert.True(_cancellationTokenService.TryGet(replacement.Key, out var registered));
            Assert.Same(replacement.Token, registered);
            Assert.False(replacement.Token.IsCancellationRequested);
            Assert.False(_matchRepo.Get(match.Id)!.GetGameSession(1)!.Result.IsConcluded);
            _cancellationTokenService.Cancel(replacement.Key);
            _workQueueService.Verify(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData((int)TurnDeadlineAction.PlayTurn, false)]
        [InlineData((int)TurnDeadlineAction.PlayTurn, true)]
        [InlineData((int)TurnDeadlineAction.RespondToCube, false)]
        [InlineData((int)TurnDeadlineAction.AcceptNextGame, false)]
        [InlineData((int)TurnDeadlineAction.StartMatch, false)]
        public async Task QueuedTurnDeadlineChecksWhetherActionIsStillOwed(int actionValue, bool remove)
        {
            // Arrange
            var action = (TurnDeadlineAction)actionValue;
            var (match, hub, _) = await CreatePersistenceFixture(startMatch: action != TurnDeadlineAction.StartMatch);
            await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var current = lease.Get()!;
            var playerId = current.Player1.Id;
            if (action == TurnDeadlineAction.RespondToCube)
            {
                ((IDoubleCubeMatchSession)current).OfferDouble(playerId);
                playerId = current.Player2.Id;
            }
            else if (action == TurnDeadlineAction.AcceptNextGame)
            {
                current.ResignGame(current.Player2.Id);
            }
            Assert.True(lease.Commit());
            var deadline = (await hub.Lifecycle.RegisterTurnDeadlineAsync(current, playerId))!;
            using var generation = deadline.Token;
            Assert.Equal(action, deadline.Obligation.Action);
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);

            // Act: deliberately leave the same registration in place so the obligation check is exercised.
            var expiry = hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
            Assert.False(expiry.IsCompleted);
            if (remove)
            {
                Assert.True(lease.TryRemove());
            }
            else
            {
                switch (action)
                {
                    case TurnDeadlineAction.PlayTurn:
                        var game = current.GetGameSession(1)!;
                        game.NextTurn(current.Player2.Id);
                        game.NextTurn(playerId);
                        break;
                    case TurnDeadlineAction.RespondToCube:
                        ((IDoubleCubeMatchSession)current).AcceptDouble(playerId);
                        break;
                    case TurnDeadlineAction.StartMatch:
                        current.Player1.SetStartDiceRoll(4);
                        current.Player1.AcceptNextGame();
                        break;
                    case TurnDeadlineAction.AcceptNextGame:
                        current.Player1.AcceptNextGame();
                        break;
                }
                Assert.True(lease.Commit());
            }
            await lease.DisposeAsync();
            await expiry;

            // Assert
            Assert.Equal(remove, _matchRepo.Get(match.Id) == null);
            Assert.False(_cancellationTokenService.TryGet(deadline.Key, out _));
            _workQueueService.Verify(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
            _workQueueService.Verify(queue => queue.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ReconnectReplacesTurnDeadlineBeforeQueuedExpiryCanForfeit()
        {
            // Arrange
            var fixture = await CreateBotLobbyFixture(MatchModus.Ranked);
            var hub = fixture.Hub;
            var id = fixture.Session.Id;
            var player = fixture.Session.Player1.Id;
            await hub.StartMatchAsync(id.ToString());
            await using var lease = await _matchRepo.AcquireStateAsync(id, TestContext.Current.CancellationToken);
            var original = (await hub.Lifecycle.RegisterTurnDeadlineAsync(lease.Get()!, player))!;
            using var generation = original.Token;
            _deadlineClock.SetUtcNow(original.ExpiresAt);

            // Act
            hub.Context = new HubCallerContextStub("replacement", player, id);
            var reconnect = hub.OnConnectedAsync();
            var expiry = hub.Lifecycle.HandleTurnTimeoutAsync(original, TestContext.Current.CancellationToken);
            Assert.False(reconnect.IsCompleted);
            Assert.False(expiry.IsCompleted);
            await lease.DisposeAsync();
            await Task.WhenAll(reconnect, expiry);

            // Assert
            Assert.True(original.Token.IsCancellationRequested);
            Assert.True(_cancellationTokenService.TryGet(original.Key, out var replacement));
            Assert.NotSame(original.Token, replacement);
            Assert.Equal("replacement", _matchRepo.Get(id)!.Player1.ConnectionId);
            Assert.False(_matchRepo.Get(id)!.GetGameSession(1)!.Result.IsConcluded);
            _cancellationTokenService.Cancel(original.Key);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task TurnDeadlineSurvivesRollAndMoveAndOnlyPublishesOnce(bool moveOnce)
        {
            // Arrange
            var (match, hub, _) = await CreatePersistenceFixture();
            var player = match.Player1.Id;
            await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var current = lease.Get()!;
            var deadline = (await hub.Lifecycle.RegisterTurnDeadlineAsync(current, player))!;
            using var generation = deadline.Token;
            var game = current.GetGameSession(1)!;
            game.SetDiceRolls([2, 1], true);
            if (moveOnce)
            {
                var move = game.GetLegalMoveSequences(true).First().Moves.First();
                current.MoveCheckers(player, move.From, move.To);
            }
            Assert.True(lease.Commit());
            await lease.DisposeAsync();

            // Act
            await hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
            Assert.False(_matchRepo.Get(match.Id)!.GetGameSession(1)!.Result.IsConcluded);
            await using var expiryLease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);
            var first = hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
            var duplicate = hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);
            Assert.False(first.IsCompleted);
            Assert.False(duplicate.IsCompleted);
            await expiryLease.DisposeAsync();
            await Task.WhenAll(first, duplicate);

            // Assert
            var concluded = _matchRepo.Get(match.Id)!.GetGameSession(1)!;
            Assert.Equal(GameResult.Resign, concluded.Result.WinnerResult);
            var history = concluded.GetHistory(player, match.Player2.Id).ToString();
            Assert.Contains(";[Interrupted Turn 'true']", history);
            _workQueueService.Verify(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
            _cancellationTokenService.CancelForMatch(match.Id, CancellationTokenCategory.Turn);
        }

        [Fact]
        public async Task TurnDeadlineCannotForfeitWhileTheOpponentIsDisconnected()
        {
            // Arrange
            var (match, hub, _) = await CreatePersistenceFixture();
            var deadline = (await hub.Lifecycle.RegisterTurnDeadlineAsync(match, match.Player1.Id))!;
            using var generation = deadline.Token;
            using var disconnect = new CancellationTokenSource();
            var disconnectKey = new CancellationTokenKey
            {
                MatchId = match.Id, PlayerId = match.Player2.Id, Category = CancellationTokenCategory.Disconnect
            };
            _cancellationTokenService.Store(disconnectKey, disconnect);
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);

            // Act
            await hub.Lifecycle.HandleTurnTimeoutAsync(deadline, TestContext.Current.CancellationToken);

            // Assert
            Assert.False(_matchRepo.Get(match.Id)!.GetGameSession(1)!.Result.IsConcluded);
            Assert.False(_cancellationTokenService.TryGet(deadline.Key, out _));
            Assert.True(_cancellationTokenService.TryGet(disconnectKey, out var registered));
            Assert.Same(disconnect, registered);
            _cancellationTokenService.Cancel(disconnectKey);
        }

        [Fact]
        public async Task FirstDisconnectExpiryKeepsItsMarkerUntilSecondDeadlineElapses()
        {
            // Arrange
            var (match, hub, _) = await CreatePersistenceFixture();
            var lifecycle = hub.Lifecycle;
            var first = _playerConnRepo.AddOrUpdate(match.Player1.Id, match.Player1.ConnectionId).Value;
            var second = _playerConnRepo.AddOrUpdate(match.Player2.Id, match.Player2.ConnectionId).Value;
            first.DisconnectGracePeriod = TimeSpan.Zero;
            first.LastSeenUtc = second.LastSeenUtc = lifecycle.UtcNow;
            var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var firstExpiry = lifecycle.StartDisconnectGraceTimer(first, match.Id);
            var secondExpiry = lifecycle.StartDisconnectGraceTimer(second, match.Id);
            hub.Dispose();
            await lease.DisposeAsync();

            // Act
            await using (var afterFirst = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken))
            {
                Assert.NotNull(afterFirst.Get());
                Assert.False(firstExpiry.IsCompleted);
                Assert.Equal(2, ((LocalCancelTokenService)_cancellationTokenService).Count);
            }
            _deadlineClock.SetUtcNow(_deadlineClock.GetUtcNow() + second.DisconnectGracePeriod);
            _deadlineClock.FireDueTimers();
            await Task.WhenAll(firstExpiry, secondExpiry).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Assert
            Assert.Null(_matchRepo.Get(match.Id));
            Assert.Equal(0, ((LocalCancelTokenService)_cancellationTokenService).Count);
            Assert.Empty(_completedMatches);
        }

        [Fact]
        public async Task RepeatedDisconnectExpiriesReleaseHumanMatchState()
        {
            for (var cycle = 0; cycle < 3; cycle++)
            {
                // Arrange
                var (match, hub, _) = await CreatePersistenceFixture();
                hub.Context = new HubCallerContextStub(match.Player1.ConnectionId, match.Player1.Id, match.Id);
                await hub.OnConnectedAsync();
                _playerConnRepo.AddOrUpdate(match.Player2.Id, match.Player2.ConnectionId);
                _playerConnRepo.Get(match.Player1.Id)!.DisconnectGracePeriod = TimeSpan.Zero;

                // Act
                await hub.OnDisconnectedAsync(null);
                hub.Dispose();
                // Zero grace queues expiry behind the disconnect handler on the same match lease.
                await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
                await hub.Lifecycle.StopAsync(TestContext.Current.CancellationToken);

                // Assert
                Assert.Null(lease.Get());
                Assert.Equal(0, _matchRepo.Count);
                Assert.Null(_playerConnRepo.Get(match.Player1.Id));
                Assert.Null(_playerConnRepo.Get(match.Player2.Id));
                Assert.Equal(0, ((LocalCancelTokenService)_cancellationTokenService).Count);
            }
        }

        [Fact]
        public async Task ShutdownDrainsDeadlinesWaitingForTheMatchLease()
        {
            // Arrange
            var (match, hub, _) = await CreatePersistenceFixture();
            var lifecycle = hub.Lifecycle;
            await using var lease = await _matchRepo.AcquireStateAsync(match.Id, TestContext.Current.CancellationToken);
            var deadline = (await lifecycle.RegisterTurnDeadlineAsync(match, match.Player1.Id))!;
            _deadlineClock.SetUtcNow(deadline.ExpiresAt);
            var expiry = lifecycle.RunTurnTimerAsync(deadline);
            Assert.False(expiry.IsCompleted);
            var player = new PlayerConnection(match.Player2.Id, match.Player2.ConnectionId)
            {
                DisconnectGracePeriod = TimeSpan.Zero
            };
            var disconnect = lifecycle.StartDisconnectGraceTimer(player, match.Id);
            hub.Dispose();

            // Act
            await lifecycle.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Assert
            Assert.True(expiry.IsCompletedSuccessfully);
            Assert.True(disconnect.IsCompletedSuccessfully);
            Assert.Equal(0, ((LocalCancelTokenService)_cancellationTokenService).Count);
            Assert.False(lease.Get()!.IsMatchOver());
            Assert.Empty(_completedMatches);
        }

        [Fact]
        public async Task DelayedTurnWarningKeepsOriginalDeadlineAndDoesNotDelayExpiry()
        {
            // Arrange
            var (match, hub, client) = await CreatePersistenceFixture();
            var warning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completeWarning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.Setup(proxy => proxy.SendCoreAsync(ServerEventTypes.TurnTimerEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, object[] args, CancellationToken _) =>
                {
                    warning.SetResult(((EventResponseContract<EventTurnTimerPayload>)args[0]).Payload);
                    return completeWarning.Task;
                });
            _workQueueService.Setup(queue => queue.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()))
                .Callback(() => published.SetResult()).Returns(Task.CompletedTask);
            var deadline = (await hub.Lifecycle.RegisterTurnDeadlineAsync(match, match.Player1.Id))!;
            var timer = hub.Lifecycle.RunTurnTimerAsync(deadline);
            hub.Dispose();
            var cancellation = TestContext.Current.CancellationToken;

            // Act
            try
            {
                _deadlineClock.SetUtcNow(deadline.WarnAt.AddSeconds(5));
                _deadlineClock.FireDueTimers();
                var payload = await warning.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
                Assert.Equal(deadline.ExpiresAt.UtcDateTime, payload.TurnExpiration);

                _deadlineClock.SetUtcNow(deadline.ExpiresAt);
                _deadlineClock.FireDueTimers();
                await published.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);

                // Assert: expiry applied while SignalR still held the warning send.
                Assert.False(completeWarning.Task.IsCompleted);
                Assert.True(_matchRepo.Get(match.Id)!.GetGameSession(1)!.Result.IsConcluded);
            }
            finally
            {
                completeWarning.TrySetResult();
                _cancellationTokenService.Cancel(deadline.Key);
                await timer.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
                _cancellationTokenService.CancelForMatch(match.Id, CancellationTokenCategory.Turn);
            }
        }

        private async Task<(IMatchSessionModel, MatchLobbyHub, MatchLobbyHub, Mock<IHubCallerClients>, string groupName)> SetupPlayerVsPlayerMatchSession(
            MatchVariant variant,
            MatchModus modus,
            MatchType type,
            Guid player1Id,
            Guid player2Id)
        {
            var queueKey = new QueueKey(variant, modus, type, BotLevel.Hard);
            var matchId = await CreatePlayerVsPlayerMatchLobbyAsync(queueKey, player1Id, player2Id);
            var matchIdStr = matchId.ToString();
            var matchService = GetService(modus);

            Assert.True(matchService.TryFindMatchLobby(matchId, out var lobby));
            Assert.NotNull(lobby);
            var groupName = lobby.GroupName;

            var mockClients = new Mock<IHubCallerClients>();
            var mockGroups = new Mock<IGroupManager>();
            var mockGroup = new Mock<IClientProxy>();
            var dice = new Mock<IDiceService>();
            dice.SetupSequence(service => service.Roll(1, 6)).Returns([2]).Returns([1]);
            var diceFactory = new Mock<IDiceServiceFactory>();
            diceFactory.Setup(factory => factory.Create(It.IsAny<DiceServiceType>())).Returns(dice.Object);

            // client 1
            var player1ConnectionId = "human-" + Guid.NewGuid();
            var context1 = new HubCallerContextStub(player1ConnectionId);
            var hub1 = new MatchLobbyHub(BuildServiceProvider(matchService, diceFactory.Object, clients: mockClients.Object, groups: mockGroups.Object))
            {
                Clients = mockClients.Object,
                Groups = mockGroups.Object,
                Context = context1
            };

            // client 2
            var player2ConnectionId = "human-" + Guid.NewGuid();
            var context2 = new HubCallerContextStub(player2ConnectionId);
            var hub2 = new MatchLobbyHub(BuildServiceProvider(matchService, diceFactory.Object, clients: mockClients.Object, groups: mockGroups.Object))
            {
                Clients = mockClients.Object,
                Groups = mockGroups.Object,
                Context = context2
            };

            mockClients.Setup(c => c.Group(groupName)).Returns(mockGroup.Object);
            mockClients.Setup(mc => mc.Client(It.IsAny<string>())).Returns(new Mock<ISingleClientProxy>().Object);
            mockClients.Setup(mc => mc.Caller).Returns(new Mock<ISingleClientProxy>().Object);

            await hub1.JoinMatchAsync(matchId.ToString(), player1Id.ToString());
            await hub2.JoinMatchAsync(matchId.ToString(), player2Id.ToString());

            var matchSession = _matchRepo.Get(matchId);
            Assert.NotNull(matchSession);

            Assert.Equal(player1ConnectionId, matchSession.Player1.ConnectionId);
            Assert.Equal(player2ConnectionId, matchSession.Player2.ConnectionId);

            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.MatchLobbyWaitingEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            mockClients.Verify(c => c.Group(groupName).SendCoreAsync(ServerEventTypes.MatchLobbyFoundEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchWaitingForStartEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchWaitingForStartEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));

            await hub1.StartMatchAsync(matchIdStr);
            await hub2.StartMatchAsync(matchIdStr);

            matchSession = _matchRepo.Get(matchId)!;
            Assert.NotNull(matchSession);

            // only called once for the first start match command call for the second player
            mockClients.Verify(c => c.Caller.SendCoreAsync(ServerEventTypes.MatchWaitingEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Once);
            // the start match command exposes a match start event for the current match state
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.MatchStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            // and simultaneously a game started event for the initial board state including the starting rolls
            mockClients.Verify(c => c.Client(player1ConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            mockClients.Verify(c => c.Client(player2ConnectionId).SendCoreAsync(ServerEventTypes.GameStartedEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));

            // we ensure that one player has a higher starting roll than the other
            Assert.NotEqual(matchSession.Player1.StartDiceRoll, matchSession.Player2.StartDiceRoll);
            Assert.NotNull(matchSession.Player1.StartDiceRoll);
            Assert.NotNull(matchSession.Player2.StartDiceRoll);
            Assert.True(matchSession.Player1.StartDiceRoll > matchSession.Player2.StartDiceRoll || matchSession.Player2.StartDiceRoll > matchSession.Player1.StartDiceRoll);

            // the match start command should clean up the match lobby
            var matchmakingService = GetService(modus);
            var found = matchmakingService.TryFindMatchLobby(matchId, out var startedLobby);
            Assert.False(found);
            Assert.Null(startedLobby);

            return (matchSession, hub1, hub2, mockClients, groupName);
        }

        private async Task<Guid> CreatePlayerVsBotMatchLobbyAsync(QueueKey queueKey, Guid playerId)
        {
            var matchService = GetService(queueKey.MatchModus);
            var ticket = await matchService.JoinQueueAsync(playerId, queueKey);
            var payload = ticket.ToPayload();
            matchService.TryFindTicket(ticket.Id, out var entry);
            Assert.Null(entry);
            matchService.TryFindMatchLobby(ticket.Id, out var lobby);
            Assert.NotNull(lobby);
            // A bot join is paired at once, but its payload still carries the queue ID; the client polls for the match.
            Assert.Equal(TicketStatus.WaitingForOpponent, payload.Status);
            Assert.Equal(ticket.Id, payload.QueueId);
            Assert.Null(payload.MatchId);
            return lobby.MatchId;
        }

        private async Task<Guid> CreatePlayerVsPlayerMatchLobbyAsync(QueueKey queueKey, Guid player1Id, Guid player2Id)
        {
            var matchService = GetService(queueKey.MatchModus);
            var ticket1 = await matchService.JoinQueueAsync(player1Id, queueKey);
            var queueContract1 = ticket1.ToPayload();
            Assert.Equal(TicketStatus.WaitingForOpponent, queueContract1.Status);
            var ticket2 = await matchService.JoinQueueAsync(player2Id, queueKey);
            var queueContract2 = ticket2.ToPayload();
            Assert.Equal(TicketStatus.WaitingForOpponent, queueContract2.Status);

            await matchService.MatchQueuedPlayersAsync();
            matchService.TryFindMatchLobby(ticket1.Id, out var lobby1);
            Assert.NotNull(lobby1);
            matchService.TryFindMatchLobby(ticket2.Id, out var lobby2);
            Assert.NotNull(lobby2);
            Assert.Equal(lobby1.MatchId, lobby1.MatchId);
            return lobby1.MatchId;
        }

        private async Task<(IMatchSessionModel Session, MatchLobbyHub Hub, Mock<ISingleClientProxy> Client)> CreateActiveBotTurnFixture(
            IBotService bot, Action<IGameSessionModel>? configure = null, MatchType type = MatchType.SevenPointGame)
        {
            var fixture = await CreatePersistenceFixture(player2Starts: true, modus: MatchModus.Ranked, botService: bot, type: type, botOpponent: true);
            await using var lease = await _matchRepo.AcquireStateAsync(fixture.Session.Id);
            fixture.Session = lease.Get()!;
            var game = fixture.Session.GetGameSession(1)!;
            configure?.Invoke(game);
            game.SetDiceRolls([2, 1], false);
            Assert.True(lease.Commit());
            fixture.Hub.Context = new HubCallerContextStub(fixture.Session.Player1.ConnectionId, fixture.Session.Player1.Id, fixture.Session.Id);
            return fixture;
        }

        private static CancellationTokenKey BotRecoveryKey(IMatchSessionModel session) => new()
        {
            MatchId = session.Id,
            PlayerId = session.Player2.Id,
            Category = CancellationTokenCategory.BotRecovery
        };

        private async Task<(IMatchSessionModel Session, MatchLobbyHub Hub, Mock<ISingleClientProxy> Client)> CreatePersistenceFixture(
            bool startMatch = true,
            bool player2Starts = false,
            MatchModus modus = MatchModus.Normal,
            IBotService? botService = null,
            MatchType type = MatchType.SevenPointGame,
            bool botOpponent = false)
        {
            await using var setupLease = await _matchRepo.AcquireStateAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
            var session = setupLease.Create(new QueueKey(MatchVariant.Backgammon, modus, type, BotLevel.Hard));
            var player1 = new PlayerConnection(_player1Id);
            player1.SetConnectionId("player1");
            var player2 = new PlayerConnection(_player2Id);
            player2.SetConnectionId(modus == MatchModus.Bot || botOpponent ? WellKnownBotPlayers.ConnectionId : "player2");
            session.JoinSession(player1);
            session.JoinSession(player2);
            if (startMatch)
            {
                session.Player1.SetStartDiceRoll(2);
                session.Player2.SetStartDiceRoll(1);
                session.Player1.AcceptNextGame();
                session.Player2.AcceptNextGame();
                session.StartMatch(player2Starts ? player2.Id : player1.Id);
            }
            Assert.True(setupLease.Commit());

            var dice = new Mock<IDiceService>();
            dice.SetupSequence(service => service.Roll(1, 6)).Returns([2]).Returns([1]);
            var diceFactory = new Mock<IDiceServiceFactory>();
            diceFactory.Setup(factory => factory.Create(It.IsAny<DiceServiceType>())).Returns(dice.Object);
            var client = new Mock<ISingleClientProxy>();
            var clients = new Mock<IHubCallerClients>();
            clients.Setup(value => value.Client(It.IsAny<string>())).Returns(client.Object);
            clients.Setup(value => value.Caller).Returns(client.Object);
            clients.Setup(value => value.Group(It.IsAny<string>())).Returns(client.Object);
            var groups = new Mock<IGroupManager>().Object;
            var hub = new MatchLobbyHub(BuildServiceProvider(GetService(modus), diceFactory.Object, botService, clients.Object, groups))
            {
                Clients = clients.Object,
                Groups = groups,
                Context = new HubCallerContextStub(player2Starts ? player2.ConnectionId! : player1.ConnectionId!)
            };
            return (session, hub, client);
        }

        private List<IMatchSessionModel> CaptureStoredSessions(Mock<ISingleClientProxy> client, Guid matchId, string eventName, bool failSend = false)
        {
            var snapshots = new List<IMatchSessionModel>();
            client.Setup(value => value.SendCoreAsync(eventName, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Callback(() => snapshots.Add(_matchRepo.Get(matchId)!))
                .Returns(() => failSend ? Task.FromException(new InvalidOperationException("Client send failed.")) : Task.CompletedTask);
            return snapshots;
        }

        private ServiceProvider BuildServiceProvider(IMatchmakingService matchmakingService, IDiceServiceFactory? diceFactory = null,
            IBotService? botService = null, IHubCallerClients? clients = null, IGroupManager? groups = null)
        {
            var services = new ServiceCollection();
            services.AddSingleton(_workQueueService.Object);
            services.AddSingleton(matchmakingService);
            services.AddSingleton<IMatchSessionRepository>(_matchRepo);
            services.AddSingleton<ITurnDeadlineRegistration, LocalTurnDeadlineRegistration>();
            services.AddSingleton<LobbyCleanupService>();
            services.AddSingleton<MatchLifecycleService>();
            services.AddSingleton(diceFactory ?? _diceFactory);
            services.AddKeyedSingleton(WellKnownBotServices.WildBg, _wildBgBot);
            services.AddKeyedSingleton(WellKnownBotServices.Mars, botService ?? _marsBot);
            services.AddSingleton<IPlayerConnectionRepository>(_playerConnRepo);
            services.AddSingleton(_cancellationTokenService);
            services.AddSingleton(_botRecovery);
            services.AddSingleton<TimeProvider>(_deadlineClock);
            services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
            var configuration = new ConfigurationBuilder().Build();
            services.AddAnalysisServices(configuration);
            var background = new Mock<IHubClients>();
            if (clients != null)
            {
                background.Setup(value => value.Client(It.IsAny<string>())).Returns((string id) => clients.Client(id));
                background.Setup(value => value.Group(It.IsAny<string>())).Returns((string group) => clients.Group(group));
            }
            var context = new Mock<IHubContext<MatchLobbyHub>>();
            context.SetupGet(value => value.Clients).Returns(background.Object);
            context.SetupGet(value => value.Groups).Returns(groups ?? new Mock<IGroupManager>().Object);
            services.AddSingleton(context.Object);
            services.AddSingleton<IMatchEventDelivery, MatchEventDelivery>();
            return services.BuildServiceProvider();
        }

        private LocalMatchmakingServiceBase GetService(MatchModus modus)
        {
            if (modus == MatchModus.Normal)
            {
                return _normalService;
            }
            else if (modus == MatchModus.Ranked)
            {
                return _rankedService;
            }
            else if (modus == MatchModus.Bot)
            {
                return _botMatchService;
            }
            throw new InvalidOperationException("not good");
        }

        public class HubCallerContextStub : HubCallerContext
        {
            private readonly string _connectionId;
            private readonly ClaimsPrincipal? _user;

            public HubCallerContextStub(string connectionId, Guid? playerId = null, Guid? matchId = null,
                CancellationToken connectionAborted = default)
            {
                _connectionId = connectionId;
                ConnectionAborted = connectionAborted;
                if (playerId.HasValue && matchId.HasValue)
                {
                    _user = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("playerId", playerId.Value.ToString()),
                        new Claim("matchId", matchId.Value.ToString())
                    }));
                }
            }

            public override string ConnectionId => _connectionId;

            public override string? UserIdentifier => null;

            public override ClaimsPrincipal? User => _user;

            public override IDictionary<object, object?> Items => new Dictionary<object, object?>();

            public override IFeatureCollection Features => new FeatureCollection();

            public override CancellationToken ConnectionAborted { get; }

            public override void Abort()
            {
                // pass
            }
        }
    }
}
