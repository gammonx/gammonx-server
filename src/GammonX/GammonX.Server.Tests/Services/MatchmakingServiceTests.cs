using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Models;
using GammonX.Server.Repository;
using GammonX.Server.Services;

using Moq;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Services
{
    public class MatchmakingServiceTests
    {
        [Theory]
        [InlineData(MatchModus.Normal, false)]
        [InlineData(MatchModus.Ranked, false)]
        [InlineData(MatchModus.Bot, true)]
        [InlineData(MatchModus.Ranked, true)]
        public async Task LobbyIndexResolvesAllIdsAndRemovesOnlyTheSelectedMatch(MatchModus modus, bool botOpponent)
        {
            // Arrange
            var connections = new LocalPlayerConnectionRepository();
            LocalMatchmakingServiceBase mode = modus switch
            {
                MatchModus.Normal => new LocalNormalMatchmakingService(connections),
                MatchModus.Ranked => new LocalRankedMatchmakingService(connections, new Mock<IRepositoryClient>().Object) { BotFallbackGrace = TimeSpan.Zero },
                _ => new LocalBotMatchmakingService(connections)
            };
            var matcher = new LocalCompositeMatchmakingService(connections);
            matcher.AddService(modus, mode);
            var key = new QueueKey(MatchVariant.Backgammon, modus, MatchType.FivePointGame, BotLevel.Hard);
            var first = await CreateLobby();
            var second = await CreateLobby();
            Assert.Equal(2, matcher.GetMatchLobbies().Length);
            var unknownId = Guid.NewGuid();
            Assert.False(matcher.TryFindMatchLobby(unknownId, out var missing));
            Assert.Null(missing);
            Assert.False(matcher.TryRemoveMatchLobby(unknownId));

            // Act: competing removals must remove both queue aliases exactly once.
            var removals = await Task.WhenAll(Enumerable.Range(0, 16)
                .Select(_ => Task.Run(() => matcher.TryRemoveMatchLobby(first.Lobby.MatchId))));

            // Assert
            Assert.Single(removals, removed => removed);
            foreach (var id in first.QueueIds.Append(first.Lobby.MatchId))
            {
                Assert.False(matcher.TryFindMatchLobby(id, out var removed));
                Assert.Null(removed);
            }
            foreach (var id in second.QueueIds.Append(second.Lobby.MatchId))
            {
                Assert.True(matcher.TryFindMatchLobby(id, out var remaining));
                Assert.Same(second.Lobby, remaining);
            }
            Assert.Same(second.Lobby, Assert.Single(matcher.GetMatchLobbies()));

            async Task<(MatchLobby Lobby, Guid[] QueueIds)> CreateLobby()
            {
                var entry1 = await matcher.JoinQueueAsync(Guid.NewGuid(), key);
                var ids = new List<Guid> { entry1.Id };
                if (!botOpponent)
                {
                    var entry2 = await matcher.JoinQueueAsync(Guid.NewGuid(), key);
                    ids.Add(entry2.Id);
                }
                await matcher.MatchQueuedPlayersAsync();
                Assert.True(matcher.TryFindMatchLobby(entry1.Id, out var lobby));
                Assert.NotNull(lobby);
                foreach (var id in ids.Append(lobby.MatchId))
                {
                    Assert.True(matcher.TryFindMatchLobby(id, out var byId));
                    Assert.Same(lobby, byId);
                }
                foreach (var queueId in ids)
                {
                    Assert.False(matcher.TryRemoveMatchLobby(queueId));
                    Assert.True(matcher.TryFindMatchLobby(queueId, out var byQueueId));
                    Assert.Same(lobby, byQueueId);
                }

                return (lobby, ids.ToArray());
            }
        }

        [Theory]
        [InlineData("match-to-match")]
        [InlineData("match-to-queue")]
        [InlineData("queue-to-match")]
        [InlineData("queue-to-queue")]
        [InlineData("same-registration")]
        [InlineData("duplicate-queue")]
        public void LobbyIdCollisionDoesNotPartiallyRegisterLobby(string collision)
        {
            // Arrange
            var connections = new LocalPlayerConnectionRepository();
            var matcher = new TestMatchmakingService(connections);
            var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Unknown);
            var existingEntry = CreateTicket(key, 1500);
            var existingLobby = new MatchLobby(Guid.NewGuid(), key, connections.GetOrCreate(existingEntry.PlayerId));
            matcher.Register(existingLobby, existingEntry);

            var matchId = collision switch
            {
                "match-to-match" => existingLobby.MatchId,
                "match-to-queue" => existingEntry.Id,
                _ => Guid.NewGuid()
            };
            var queueId = collision switch
            {
                "queue-to-match" => existingLobby.MatchId,
                "queue-to-queue" => existingEntry.Id,
                "same-registration" => matchId,
                _ => Guid.NewGuid()
            };
            var ticket = new LobbyTicket(queueId, Guid.NewGuid(), key, DateTime.UtcNow, 1500);
            var lobby = new MatchLobby(matchId, key, connections.GetOrCreate(ticket.PlayerId));
            var tickets = collision == "duplicate-queue" ? new[] { ticket, ticket } : new[] { ticket };

            // Act
            Assert.Throws<InvalidOperationException>(() => matcher.Register(lobby, tickets));

            // Assert
            Assert.Same(existingLobby, Assert.Single(matcher.GetMatchLobbies()));
            foreach (var id in new[] { existingLobby.MatchId, existingEntry.Id })
            {
                Assert.True(matcher.TryFindMatchLobby(id, out var found));
                Assert.Same(existingLobby, found);
            }

            foreach (var id in new[] { matchId, queueId }.Except(new[] { existingLobby.MatchId, existingEntry.Id }))
            {
                Assert.False(matcher.TryFindMatchLobby(id, out var found));
                Assert.Null(found);
            }
        }

        [Fact]
        public async Task FailedLobbyPublicationKeepsBothTicketsAvailableForRetry()
        {
            // Arrange
            var connections = new LocalPlayerConnectionRepository();
            var mode = new TestMatchmakingService(connections);
            var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
            var first = await mode.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
            var second = await mode.JoinQueueAsync(Guid.NewGuid(), key, TestContext.Current.CancellationToken);
            var collision = new MatchLobby(first.Id, key, connections.GetOrCreate(Guid.NewGuid()));
            mode.Register(collision, CreateTicket(key, 0));

            // Act
            await Assert.ThrowsAsync<InvalidOperationException>(() => mode.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken));

            // Assert
            Assert.True(mode.TryFindTicket(first.Id, out var pendingFirst));
            Assert.Same(first, pendingFirst);
            Assert.True(mode.TryFindTicket(second.Id, out var pendingSecond));
            Assert.Same(second, pendingSecond);

            Assert.True(mode.TryRemoveMatchLobby(collision.MatchId));
            await mode.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
            Assert.True(mode.TryFindMatchLobby(first.Id, out var lobby));
            Assert.True(mode.TryFindMatchLobby(second.Id, out var sameLobby));
            Assert.Same(lobby, sameLobby);
            Assert.Empty(mode.GetTickets());
            Assert.False(await mode.LeaveQueueAsync(first, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task RankedJoinUsesRatingForRequestedMatchType()
        {
            var playerId = Guid.NewGuid();
            var repository = new Mock<IRepositoryClient>();

            repository
                .Setup(value => value.GetRatingAsync(
                    playerId,
                    MatchVariant.Tavli,
                    MatchType.FivePointGame,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PlayerRatingResponseContract { Rating = 1375 });
            
            var service = new LocalRankedMatchmakingService(new LocalPlayerConnectionRepository(), repository.Object) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Tavli, MatchModus.Ranked, MatchType.FivePointGame, BotLevel.Hard);

            var ticket = await service.JoinQueueAsync(playerId, queueKey, TestContext.Current.CancellationToken);

            Assert.Equal(1375, ticket.CurrentRating);
            repository.VerifyAll();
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
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.SevenPointGame)]
        public async Task ConcurrentMatchingDoesNotDoubleMatchPlayers(MatchVariant variant, MatchModus modus, MatchType type)
        {
            // setup services
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var rankedMatcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var normalMatcher = new LocalNormalMatchmakingService(playerConnRepo);
            var botMatcher = new LocalBotMatchmakingService(playerConnRepo);
            var matcher = new LocalCompositeMatchmakingService(playerConnRepo);
            matcher.AddService(MatchModus.Ranked, rankedMatcher);
            matcher.AddService(MatchModus.Normal, normalMatcher);
            matcher.AddService(MatchModus.Bot, botMatcher);

            var queueKey = new QueueKey(variant, modus, type, BotLevel.Hard);
            LocalMatchmakingServiceBase mode = modus switch
            {
                MatchModus.Normal => normalMatcher,
                MatchModus.Ranked => rankedMatcher,
                _ => botMatcher
            };

            const int playerCount = 100;

            // we only want a rating increase up to 50 (first search range)
            var tickets = Enumerable.Range(0, playerCount).Select(i => CreateTicket(queueKey, 1500 + (double)i / 2));

            foreach (var ticket in tickets)
            {
                mode.Enqueue(ticket);
            }

            // run matcher concurrently
            var tasks = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(async () => await matcher.MatchQueuedPlayersAsync()))
                .ToArray();

            await Task.WhenAll(tasks);

            // assert
            var matchLobbies = matcher.GetMatchLobbies();
            var matchedPlayers = matchLobbies                
                .SelectMany(l => new[] { l.Player1, l.Player2 })
                .Where(player => player != null && !player.IsBot)
                .Select(player => player!.Id)
                .ToList();

            // no duplicates
            Assert.True(matchedPlayers.Count <= playerCount);
            Assert.Equal(matchLobbies.Length, matchLobbies.Select(lobby => lobby.MatchId).Distinct().Count());
            Assert.Equal(matchedPlayers.Count, matchedPlayers.Distinct().Count());

            // no missing players
            var unmatched = matcher.GetTickets().Select(e => e.PlayerId);

            Assert.Empty(matchedPlayers.Intersect(unmatched));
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
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Backgammon, MatchModus.Bot, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavla, MatchModus.Bot, MatchType.SevenPointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.CashGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.FivePointGame)]
        [InlineData(MatchVariant.Tavli, MatchModus.Bot, MatchType.SevenPointGame)]
        public async Task ConcurrentEnqueueDoesNotLosePlayers(MatchVariant variant, MatchModus modus, MatchType type)
        {
            // setup services
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var rankedMatcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var normalMatcher = new LocalNormalMatchmakingService(playerConnRepo);
            var botMatcher = new LocalBotMatchmakingService(playerConnRepo);
            var matcher = new LocalCompositeMatchmakingService(playerConnRepo);
            matcher.AddService(MatchModus.Ranked, rankedMatcher);
            matcher.AddService(MatchModus.Normal, normalMatcher);
            matcher.AddService(MatchModus.Bot, botMatcher);

            var queueKey = new QueueKey(variant, modus, type, BotLevel.Hard);
            LocalMatchmakingServiceBase mode = modus switch
            {
                MatchModus.Normal => normalMatcher,
                MatchModus.Ranked => rankedMatcher,
                _ => botMatcher
            };

            var initialEntries = Enumerable.Range(0, 20)
                .Select(_ => CreateTicket(queueKey, 1500))
                .ToList();

            foreach (var ticket in initialEntries)
            {
                mode.Enqueue(ticket);
            }

            var matchTask = Task.Run(() => matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

            var enqueueTask = Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    mode.Enqueue(CreateTicket(queueKey, 1500));
                }
            },
            TestContext.Current.CancellationToken);

            await Task.WhenAll(matchTask, enqueueTask);

            var lobbies = matcher.GetMatchLobbies();
            var tickets = matcher.GetTickets();

            var matchedPlayerCount = lobbies.Sum(lobby =>
                (lobby.Player1.IsBot ? 0 : 1) + (lobby.Player2 is { IsBot: false } ? 1 : 0));
            Assert.Equal(40, tickets.Length + matchedPlayerCount);
        }

        [Fact]
        public async Task LongWaitingPlayerEventuallyMatches()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);

            var oldPlayer = CreateTicket(queueKey, 1200);
            oldPlayer.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-60);

            var newPlayer = CreateTicket(queueKey, 1600);
            newPlayer.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-60);

            matcher.Enqueue(oldPlayer);
            matcher.Enqueue(newPlayer);

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            // Both players share one match lobby.
            Assert.Single(lobbies);
        }

        [Fact]
        public async Task PollingRenewsTheLastSeenTimestamp()
        {
            // Arrange
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);
            var ticket = CreateTicket(queueKey, 1200);
            var lastSeenUtc = DateTime.UtcNow - TimeSpan.FromSeconds(10);
            ticket.LastSeenUtc = lastSeenUtc;
            matcher.Enqueue(ticket);

            // Act
            var polled = await matcher.FindPendingAsync(ticket.PlayerId, ticket.Id, renew: true, TestContext.Current.CancellationToken);

            // Assert
            Assert.Same(ticket, polled);
            Assert.True(ticket.LastSeenUtc > lastSeenUtc);
        }

        [Fact]
        public async Task QueueCleansUpExpiredEntries()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);
            var ticket = CreateTicket(queueKey, 1200);
            matcher.Enqueue(ticket);

            var tickets= matcher.GetTickets();
            Assert.Single(tickets);

            await matcher.ExpireTicketsAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
            tickets = matcher.GetTickets();
            Assert.Single(tickets);

            await matcher.ExpireTicketsAsync(TimeSpan.FromTicks(1), TestContext.Current.CancellationToken);
            tickets = matcher.GetTickets();
            Assert.Empty(tickets);
        }

        [Fact]
        public async Task ConcurrentJoinsAcrossModesReserveOnlyOneParticipation()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var participation = new LocalMatchParticipation();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo, participation);
            var bot = new LocalBotMatchmakingService(playerConnRepo, participation);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);
            var playerId = Guid.NewGuid();

            var botKey = queueKey with { MatchModus = MatchModus.Bot };

            // Act
            var joins = new[] {
                Task.Run(() => matcher.JoinQueueAsync(playerId, queueKey)),
                Task.Run(() => bot.JoinQueueAsync(playerId, botKey))
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => Task.WhenAll(joins));

            // Assert
            var ticket = await Assert.Single(joins, task => task.IsCompletedSuccessfully);
            Assert.Equal(1, matcher.GetTickets().Length + bot.LobbyCount);
            if (ticket.QueueKey.MatchModus == MatchModus.Normal)
            {
                Assert.True(await matcher.LeaveQueueAsync(ticket, TestContext.Current.CancellationToken));
                Assert.NotNull(await bot.JoinQueueAsync(playerId, botKey, TestContext.Current.CancellationToken));
            }
        }

        [Fact]
        public async Task ExpiredTicketCannotRenewOrReleaseItsReplacement()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var participation = new LocalMatchParticipation();
            var connections = new LocalPlayerConnectionRepository();
            var normal = new LocalNormalMatchmakingService(connections, participation);
            var direct = new LocalBotMatchmakingService(connections, participation);
            var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame);
            var player = Guid.NewGuid();
            var old = await normal.JoinQueueAsync(player, key, token);
            old.LastSeenUtc = DateTime.UtcNow - TimeSpan.FromSeconds(31);

            // Act
            var replacement = await direct.JoinQueueAsync(player, key with { MatchModus = MatchModus.Bot, BotLevel = BotLevel.Hard }, token);
            var renewed = await normal.FindPendingAsync(player, old.Id, true, token);
            await normal.ReleaseParticipationAsync(player, old.Id, token);

            // Assert
            Assert.Null(renewed);
            Assert.False(await normal.LeaveQueueAsync(old, token));
            Assert.Empty(normal.GetTickets());
            Assert.NotNull(await direct.FindParticipantMatchAsync(player, replacement.Id, token));
        }

        [Fact]
        public async Task SinglePlayerCannotMatch()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            // we enqueue single player
            var ticket = CreateTicket(queueKey, 1500);
            matcher.Enqueue(ticket);

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            // player should still be in queue
            var tickets = matcher.GetTickets();
            Assert.Single(tickets);
            
            var lobbies = matcher.GetMatchLobbies();
            Assert.Empty(lobbies);
        }

        [Fact]
        public async Task NoMatchLobbiesDuplicates()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            // we enqueue 10 players
            for (int i = 0; i < 10; i++)
            {
                matcher.Enqueue(CreateTicket(queueKey, 1500));
            }

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();

            // We should have exactly 5 lobbies for 10 players.
            Assert.Equal(5, lobbies.Length);
            var matchIds = lobbies.Select(l => l.MatchId).Distinct().ToList();
            Assert.Equal(5, matchIds.Count);
        }

        [Fact]
        public async Task MatchedPlayersAreNotDuplicated()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            // we enqueue 4 players
            for (int i = 0; i < 4; i++)
            {
                matcher.Enqueue(CreateTicket(queueKey, 1500));
            }

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            var allPlayerIds = new List<Guid>();

            foreach (var lobby in lobbies)
            {
                allPlayerIds.Add(lobby.Player1.Id);
                if (lobby.Player2 != null)
                    allPlayerIds.Add(lobby.Player2.Id);
            }

            Assert.Equal(4, allPlayerIds.Count);
            Assert.Equal(4, allPlayerIds.Distinct().Count());
        }

        [Theory]
        [InlineData(1500, 1510, 5)]   // Within 50 rating diff, < 5 seconds
        [InlineData(1500, 1510, 15)]  // Within 100 rating diff, < 15 seconds
        [InlineData(1500, 1510, 35)]  // Within 200 rating diff, < 30 seconds
        [InlineData(1500, 1510, 65)]  // Within 400 rating diff, > 30 seconds
        [InlineData(1500, 1600, 5)]   // 100 rating diff, shouldn't match at 5 seconds
        [InlineData(1200, 1800, 65)]  // 600 rating diff, should not match after 30 seconds
        public async Task RankedMatchmakingRatingDifference(double rating1, double rating2, int secondsWaiting)
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);

            var entry1 = CreateTicket(queueKey, rating1);
            entry1.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-secondsWaiting);

            var entry2 = CreateTicket(queueKey, rating2);
            entry2.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-secondsWaiting);

            matcher.Enqueue(entry1);
            matcher.Enqueue(entry2);

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            var ratingDiff = Math.Abs(rating1 - rating2);

            var allowed = secondsWaiting switch { < 5 => 50, < 15 => 100, < 30 => 200, _ => 400 };
            if (ratingDiff <= allowed)
            {
                Assert.Single(lobbies);
                Assert.All(lobbies, lobby => Assert.False(lobby.Player2!.IsBot));
            }
            else
            {
                Assert.Equal(2, lobbies.Length);
                Assert.Equal(2, lobbies.Select(lobby => lobby.MatchId).Distinct().Count());
                Assert.All(lobbies, lobby => Assert.True(lobby.Player2!.IsBot));
            }
        }

        [Fact]
        public async Task RankedOldPlayerExpandsSearchRadius()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);

            // we enqueue old player with rating 1500
            var oldPlayer = CreateTicket(queueKey, 1500);
            oldPlayer.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-40);

            // we enqueue new player with very different rating 2000
            var newPlayer = CreateTicket(queueKey, 2000);
            newPlayer.EnqueuedAtUtc = DateTime.UtcNow;

            matcher.Enqueue(oldPlayer);
            matcher.Enqueue(newPlayer);

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            // Both players must meet the radius requirement; otherwise each receives a bot.
            Assert.Equal(2, lobbies.Select(lobby => lobby.MatchId).Distinct().Count());
            Assert.All(lobbies, lobby => Assert.True(lobby.Player2!.IsBot));
        }

        [Fact]
        public async Task RankedBothOldPlayersMatch()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalRankedMatchmakingService(playerConnRepo, new SimpleRepositoryClient()) { BotFallbackGrace = TimeSpan.Zero };
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame, BotLevel.Hard);

            // we enqueue two old players with different ratings
            var oldPlayer1 = CreateTicket(queueKey, 1500);
            oldPlayer1.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-40);

            var oldPlayer2 = CreateTicket(queueKey, 1800);
            oldPlayer2.EnqueuedAtUtc = DateTime.UtcNow.AddSeconds(-40);

            matcher.Enqueue(oldPlayer1);
            matcher.Enqueue(oldPlayer2);

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            // both have 400 rating diff allowed, 300 rating diff between them
            // both meet criteria, so should match
            Assert.Single(lobbies);
            var matchIds = lobbies.Select(l => l.MatchId).Distinct().ToList();
            Assert.Single(matchIds);
        }

        [Fact]
        public async Task FailedClaimRollsBackBothPlayers()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var normalMatcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            //we enqueue 4 players
            var players = Enumerable.Range(0, 4)
                .Select(_ => CreateTicket(queueKey, 1500))
                .ToList();

            foreach (var player in players)
            {
                normalMatcher.Enqueue(player);
            }

            // we run matcher multiple times - simulating concurrent access
            for (int i = 0; i < 3; i++)
            {
                await normalMatcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);
            }

            var tickets = normalMatcher.GetTickets();
            var lobbies = normalMatcher.GetMatchLobbies();

            // We should have 2 lobbies and no unmatched players.
            Assert.Equal(2, lobbies.Length);
            var matchIds = lobbies.Select(l => l.MatchId).Distinct().ToList();
            Assert.Equal(2, matchIds.Count);
            Assert.Empty(tickets);
        }

        [Fact]
        public async Task OddNumberOfPlayersLeavesOneUnmatched()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKey = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            // we enqueue 7 players (odd number)
            for (int i = 0; i < 7; i++)
            {
                matcher.Enqueue(CreateTicket(queueKey, 1500));
            }

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var tickets = matcher.GetTickets();
            var lobbies = matcher.GetMatchLobbies();

            // We should have 3 lobbies and 1 unmatched player.
            Assert.Equal(3, lobbies.Length);
            var matchIds = lobbies.Select(l => l.MatchId).Distinct().ToList();
            Assert.Equal(3, matchIds.Count);
            Assert.Single(tickets);
        }

        [Fact]
        public async Task DifferentModusQueuesAreSeparate()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var normalMatcher = new LocalNormalMatchmakingService(playerConnRepo);
            var botMatcher = new LocalBotMatchmakingService(playerConnRepo);
            var composite = new LocalCompositeMatchmakingService(playerConnRepo);
            composite.AddService(MatchModus.Normal, normalMatcher);
            composite.AddService(MatchModus.Bot, botMatcher);

            var queueKeyNormal = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);
            var queueKeyBot = new QueueKey(MatchVariant.Backgammon, MatchModus.Bot, MatchType.CashGame, BotLevel.Hard);

            // we enqueue 2 normal and 2 bot players
            normalMatcher.Enqueue(CreateTicket(queueKeyNormal, 1500));
            normalMatcher.Enqueue(CreateTicket(queueKeyNormal, 1500));
            botMatcher.Enqueue(CreateTicket(queueKeyBot, 1500));
            botMatcher.Enqueue(CreateTicket(queueKeyBot, 1500));

            await composite.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = composite.GetMatchLobbies();
            // Normal players match; directly enqueued bot tickets remain queued.
            Assert.Equal(MatchModus.Normal, Assert.Single(lobbies).QueueKey.MatchModus);
            Assert.Equal(2, composite.GetTickets().Length);
        }

        [Fact]
        public async Task DifferentVariantQueuesAreNotMatched()
        {
            var playerConnRepo = new LocalPlayerConnectionRepository();
            var matcher = new LocalNormalMatchmakingService(playerConnRepo);
            var queueKeyBackgammon = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);
            var queueKeyTavla = new QueueKey(MatchVariant.Tavla, MatchModus.Normal, MatchType.CashGame, BotLevel.Hard);

            // we enqueue 2 backgammon and 2 tavla players
            matcher.Enqueue(CreateTicket(queueKeyBackgammon, 1500));
            matcher.Enqueue(CreateTicket(queueKeyBackgammon, 1500));
            matcher.Enqueue(CreateTicket(queueKeyTavla, 1500));
            matcher.Enqueue(CreateTicket(queueKeyTavla, 1500));

            await matcher.MatchQueuedPlayersAsync(TestContext.Current.CancellationToken);

            var lobbies = matcher.GetMatchLobbies();
            var tickets = matcher.GetTickets();

            // We should have 2 lobbies and no unmatched players.
            Assert.Equal(2, lobbies.Length);
            var matchIds = lobbies.Select(l => l.MatchId).Distinct().ToList();
            Assert.Equal(2, matchIds.Count);
            Assert.Empty(tickets);

            // we verify variants are correct
            var backgammonLobbies = lobbies.Count(l => l.QueueKey.MatchVariant == MatchVariant.Backgammon);
            var tavlaLobbies = lobbies.Count(l => l.QueueKey.MatchVariant == MatchVariant.Tavla);
            Assert.Equal(1, backgammonLobbies);
            Assert.Equal(1, tavlaLobbies);
        }

        private sealed class TestMatchmakingService : LocalNormalMatchmakingService
        {
            public TestMatchmakingService(LocalPlayerConnectionRepository connections) : base(connections)
            {
            }

            public void Register(Models.MatchLobby lobby, params LobbyTicket[] tickets)
            {
                AddMatchLobby(lobby, tickets);
            }
        }

        private static LobbyTicket CreateTicket(QueueKey key, double rating)
        {
            return new LobbyTicket(Guid.NewGuid(), Guid.NewGuid(), key, DateTime.UtcNow, rating);
        }
    }
}
