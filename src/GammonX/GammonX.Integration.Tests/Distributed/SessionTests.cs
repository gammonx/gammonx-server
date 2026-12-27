using System.Net.Http.Json;
using System.Text.Json;

using Amazon.Lambda.SQSEvents;

using GammonX.Engine.Extensions;
using GammonX.Engine.History;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server;
using GammonX.Server.Analysis;
using GammonX.Server.Bot;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Queue;
using GammonX.Server.Repository;
using GammonX.Server.Services;

using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using GammonX.DynamoDb.Items;
using GammonX.Lambda;

using Moq;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(MatchVariant.Backgammon, 1, false)]
    [InlineData(MatchVariant.Backgammon, 1, true)]
    [InlineData(MatchVariant.Tavla, 1, false)]
    [InlineData(MatchVariant.Tavla, 1, true)]
    [InlineData(MatchVariant.Tavli, 1, false)]
    [InlineData(MatchVariant.Tavli, 1, true)]
    [InlineData(MatchVariant.Tavli, 2, false)]
    [InlineData(MatchVariant.Tavli, 2, true)]
    [InlineData(MatchVariant.Tavli, 3, false)]
    [InlineData(MatchVariant.Tavli, 3, true)]
    public async Task FreshReaderCanUndoCommittedMove(MatchVariant variant, int round, bool black)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var dice = Mock.Of<IDiceService>(service => service.Roll(2, 6) == new[] { 1, 2 });
        var games = new GameSessionFactory(Mock.Of<IDiceServiceFactory>(factory => factory.Create(DiceServiceType.Crypto) == dice));
        var memory = new LocalMatchSessionRepository(new MatchSessionFactory(games));
        var human = new PlayerConnection(Guid.NewGuid(), "private-handle");
        var bot = new PlayerConnection(WellKnownBotPlayers.GetBotPlayerId(BotLevel.Easy), WellKnownBotPlayers.ConnectionId);
        var queue = new DistLobbyQueue(variant, MatchModus.Bot, MatchType.SevenPointGame, BotLevel.Easy);
        var id = await CreateLobbyAsync(fixture, queue, human.Id, bot.Id, token);
        await using var lease = await memory.AcquireStateAsync(id, token);
        var match = (MatchSession)lease.Create(new(queue.Variant, queue.Mode, queue.Type, queue.BotLevel));
        match.JoinSession(black ? bot : human);
        match.JoinSession(black ? human : bot);
        var actor = human.Id;
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        var game = match.StartMatch(actor);
        for (var index = 1; index < round; index++)
        {
            match.ResignGame(bot.Id);
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            game = match.StartNextGame(actor);
        }
        if (round == 2)
        {
            // Exercise pins and a multi-page history in the same revision.
            // Place an opposing blot one pip from the active player's starting point.
            var opponent = black ? -1 : 1;
            game.BoardModel.Fields[black ? 0 : 23] -= opponent;
            game.BoardModel.Fields[black ? 22 : 1] = opponent;
            for (var index = 0; index < 8000; index++)
            {
                game.BoardModel.History.Events.Push(HistoryEventFactory.CreateRollEvent(true, 2, 4));
            }
        }
        match.RollDices(actor);
        var moves = match.GetGameState(actor).MoveSequences.Select(sequence => sequence.Moves.First());
        var move = round == 2 ? moves.First(step => step.From == 0 && step.To == 1) : moves.First();
        var canonical = black ? move.Invert(game.Modus) : move;
        match.MoveCheckers(actor, canonical.From, canonical.To);
        Assert.True(lease.Commit());
        var local = (MatchSession)memory.Get(id)!;

        // Act
        var writer = Repository(services);
        Assert.Equal(CacheOperationOutcome.Ok, (await writer.PublishAsync(local, 0, Guid.NewGuid(), token)).Outcome);
        using var freshServices = Clients(fixture);
        var loaded = (MatchSession)(await Repository(freshServices).GetAsync(id, token))!;
        Assert.Equal(JsonSerializer.Serialize(local.Capture()), JsonSerializer.Serialize(loaded.Capture()));
        loaded.UndoLastMove(actor);
        local.UndoLastMove(actor);

        // Assert
        Assert.True((black ? loaded.Player1 : loaded.Player2).IsBot);
        Assert.Null((black ? loaded.Player2 : loaded.Player1).ConnectionId);
        Assert.Equal(JsonSerializer.Serialize(local.Capture()), JsonSerializer.Serialize(loaded.Capture()));
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var head = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        var persisted = head.State!.Games[round - 1];
        Assert.Equal(black, persisted.Inverted);
        Assert.Equal(game.BoardModel.ToContract(black).Fields, persisted.BoardState.Fields);
        if (round == 2)
        {
            Assert.Equal(1, persisted.BoardState.PinnedFields![1]);
            var restoredBoard = loaded.GetGameSession(round)!.BoardModel;
            var pinPoint = black ? 22 : 1;
            Assert.Equal(0, ((IPinModel)restoredBoard).PinnedFields[pinPoint]);
            Assert.Equal(black ? -1 : 1, restoredBoard.Fields[pinPoint]);
            var first = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.ReadHistory, new(id, Hash: head.State!.Games[1].HistoryHead), null, token);
            Assert.NotNull(first.History!.Next);
        }
    }

    [Fact]
    public async Task FreshReaderCanRespondToCubeAndStartFollowingRound()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var games = new GameSessionFactory(new DiceServiceFactory());
        var first = new PlayerConnection(Guid.NewGuid(), "one");
        var second = new PlayerConnection(Guid.NewGuid(), "two");
        var id = await CreateLobbyAsync(fixture, Normal, first.Id, second.Id, token);
        var match = new BackgammonMatchSession(id, new(Normal.Variant, Normal.Mode, Normal.Type), games);
        match.JoinSession(first);
        match.JoinSession(second);
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(match.Player1.Id);
        match.OfferDouble(match.Player1.Id);
        var writer = Repository(services);
        Assert.Equal(CacheOperationOutcome.Ok, (await writer.PublishAsync(match, 0, Guid.NewGuid(), token)).Outcome);

        // Act
        using var freshServices = Clients(fixture);
        var restored = (BackgammonMatchSession)(await Repository(freshServices).GetAsync(match.Id, token))!;
        restored.AcceptDouble(restored.Player2.Id);
        match.AcceptDouble(match.Player2.Id);

        // Assert
        Assert.Equal(JsonSerializer.Serialize(match.Capture()), JsonSerializer.Serialize(restored.Capture()));
        Assert.Equal(CacheOperationOutcome.Conflict, (await writer.PublishAsync(restored, 0, Guid.NewGuid(), token)).Outcome);
        restored.ResignGame(restored.Player2.Id);
        restored.Player1.AcceptNextGame();
        restored.Player2.AcceptNextGame();
        Assert.Equal(CacheOperationOutcome.Ok, (await writer.PublishAsync(restored, 1, Guid.NewGuid(), token)).Outcome);
        var next = (await Repository(services).GetAsync(match.Id, token))!;
        var previousId = next.GetGameSession(1)!.Id;
        next.StartNextGame(next.Player1.Id);
        Assert.Equal(2, next.GameRound);
        Assert.NotEqual(previousId, next.GetGameSession(2)!.Id);
    }

    [Fact]
    public async Task IncompletePageChainCannotReplaceCommittedHead()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var first = new PlayerConnection(Guid.NewGuid(), "one");
        var second = new PlayerConnection(Guid.NewGuid(), "two");
        var id = await CreateLobbyAsync(fixture, Normal, first.Id, second.Id, token);
        using var services = Clients(fixture);
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var repository = Repository(services);
        await using var lease = await repository.AcquireStateAsync(id, token);
        var match = await lease.GetOrCreateAsync(new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame));
        match.JoinSession(first);
        match.JoinSession(second);
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(match.Player1.Id);
        Assert.True(await lease.TryCommitAsync());
        var original = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        var missing = new string('A', 64);
        var chunk = new GameHistoryChunk([new(HistoryEventType.Roll, true, [1, 2])], missing);
        original.State!.Games[0].HistoryHead = chunk.Address();

        // Act
        var stage = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, new(id, Hash: chunk.Address(), History: chunk), null, token);
        var publish = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Commit,
            new(id, 1, original.State, RequestId: Guid.NewGuid()), null, token);

        // Assert
        Assert.Equal(CacheOperationOutcome.Missing, stage.Outcome);
        Assert.Equal(CacheOperationOutcome.Missing, publish.Outcome);
        Assert.Equal(1, (await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token)).Revision);
        await repository.RefreshCountAsync(token);
        Assert.Equal(1, repository.Count);
        Assert.Equal(id, (await repository.GetPlayersMatchAsync(match.Player1.Id, token))!.Id);
        Assert.True(await lease.TryRemoveAsync());
        Assert.Null(await repository.GetAsync(id, token));
        Assert.Null(await repository.GetPlayersMatchAsync(match.Player1.Id, token));
        await repository.RefreshCountAsync(token);
        Assert.Equal(0, repository.Count);
    }

    [Fact]
    public async Task HistoryIsOnlyStagedForALobbyOrLiveSession()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var repository = Repository(services);
        var chunk = new GameHistoryChunk([new(HistoryEventType.Roll, true, [1, 2])], null);
        var (id, _, _) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        var lobbyOnly = await CreateLobbyAsync(fixture, Normal, Guid.NewGuid(), Guid.NewGuid(), token);

        // Act
        var unknownMatch = await StageAsync(Guid.NewGuid());
        var pendingLobby = await StageAsync(lobbyOnly);
        var liveSession = await StageAsync(id);
        await using (var lease = await repository.AcquireStateAsync(id, token))
        {
            Assert.True(await lease.TryRemoveAsync());
        }
        var retiredSession = await StageAsync(id);

        // Assert
        Assert.Equal(CacheOperationOutcome.Conflict, unknownMatch.Outcome);
        Assert.Equal(CacheOperationOutcome.Ok, pendingLobby.Outcome);
        Assert.Equal(CacheOperationOutcome.Ok, liveSession.Outcome);
        Assert.Equal(CacheOperationOutcome.Conflict, retiredSession.Outcome);

        Task<DistSessionResult> StageAsync(Guid matchId)
        {
            var write = new DistSessionCommand(matchId, Hash: chunk.Address(), History: chunk);
            return client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, write, null, token);
        }
    }

    [Fact]
    public async Task OversizedStateAndHistoryAreRejected()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var repository = Repository(services);
        var (id, _, _) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        var current = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        var oversizedState = current.State!;
        // Both payloads exceed the 256 KiB limit without breaking any other validation rule.
        oversizedState.LastCommand = new string('x', 300 * 1024);
        var largeValues = Enumerable.Repeat(1_000_000, 100_000).ToArray();
        var oversizedChunk = new GameHistoryChunk([new(HistoryEventType.Roll, true, largeValues)], null);
        var commit = new DistSessionCommand(id, current.Revision, oversizedState, RequestId: Guid.NewGuid());
        var stage = new DistSessionCommand(id, Hash: oversizedChunk.Address(), History: oversizedChunk);

        // Act
        var commitError = await Record.ExceptionAsync(() => client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Commit, commit, null, token));
        var stageError = await Record.ExceptionAsync(() => client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, stage, null, token));

        // Assert
        // Lambda answers invalid input with HTTP 400, which the cache client raises as an ArgumentException.
        Assert.IsType<ArgumentException>(commitError);
        Assert.IsType<ArgumentException>(stageError);
        var unchanged = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        Assert.Equal(current.Revision, unchanged.Revision);
    }

    [Fact]
    public async Task RemovalRacesAStaleCommitAndItsReceiptSurvivesNewParticipation()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        var writer = Repository(services);
        using var freshServices = Clients(fixture);
        var reader = Repository(freshServices);
        var player = new PlayerConnection(Guid.NewGuid(), "first");
        var id = await CreateLobbyAsync(fixture, Normal, player.Id, Guid.NewGuid(), token);
        var key = new QueueKey(Normal.Variant, Normal.Mode, Normal.Type);
        await using var owner = await writer.AcquireStateAsync(id, token);
        (await owner.GetOrCreateAsync(key)).JoinSession(player);
        Assert.True(await owner.TryCommitAsync());
        await using var stale = await reader.AcquireStateAsync(id, token);

        // Act
        var remove = new DistSessionCommand(id, 1, RequestId: Guid.NewGuid());
        var removalTask = client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, remove, null, token);
        var competingCommit = stale.TryCommitAsync().AsTask();
        var removal = await removalTask;
        Assert.NotEqual(removal.Outcome == CacheOperationOutcome.Ok, await competingCommit);
        if (removal.Outcome == CacheOperationOutcome.Conflict)
        {
            remove = remove with { Revision = 2, RequestId = Guid.NewGuid() };
            removal = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, remove, null, token);
        }

        var newLobby = await CreateLobbyAsync(fixture, Normal, player.Id, Guid.NewGuid(), token);
        var replay = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, remove, null, token);

        // Assert
        Assert.Equal(CacheOperationOutcome.Ok, removal.Outcome);
        Assert.Equal(CacheOperationOutcome.Ok, replay.Outcome);
        Assert.False(await stale.TryCommitAsync());
        Assert.Null(await reader.GetAsync(id, token));
        Assert.Null(await reader.GetPlayersMatchAsync(player.Id, token));
        await reader.RefreshCountAsync(token);
        Assert.Equal(0, reader.Count);

        // Leases of one match are exclusive per game server, so the fresh lease comes from another server while 'stale' stays open.
        using var lateServices = Clients(fixture);
        await using var fresh = await Repository(lateServices).AcquireStateAsync(id, token);
        (await fresh.GetOrCreateAsync(key)).JoinSession(player);
        Assert.False(await fresh.TryCommitAsync());
        var late = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove,
            remove with { RequestId = Guid.NewGuid() }, null, token);
        Assert.Equal(CacheOperationOutcome.Conflict, late.Outcome);
        Assert.False(await stale.TryCommitAsync());
        Assert.Equal(CacheOperationOutcome.Ok, (await fixture.CommandAsync(LobbyCommands.Lobby, new(newLobby), null, token)).Outcome);
    }

    [Fact]
    public async Task ExpiryRacingStartRemovesTheLobbyAndItsUnstartedSessionTogether()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var firstServer = Clients(fixture);
        using var secondServer = Clients(fixture);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, Repository(firstServer), Normal, token);
        await using var starter = await Repository(firstServer).AcquireStateAsync(id, token);
        await using var cleanup = await Repository(secondServer).AcquireStateAsync(id, token);
        var match = starter.Get()!;
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(player);
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        var start = starter.TryCommitAsync().AsTask();
        var expire = Assert.IsAssignableFrom<IDistributedMatchSessionLease>(cleanup).TryAbandonLobbyAsync(fixture.Clock.GetUtcNow().UtcDateTime).AsTask();
        await Task.WhenAll(start, expire);

        // Assert
        Assert.False(await start);
        Assert.True(await expire);
        Assert.Null(await Repository(firstServer).GetPlayersMatchAsync(player, token));
        Assert.Null(await Repository(secondServer).GetPlayersMatchAsync(opponent, token));
        Assert.Equal(CacheOperationOutcome.Missing, (await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token)).Outcome);
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task StartSurvivesLostResponsesAndOnlyOneOfTwoCompetingMovesCommits()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var firstServer = Clients(fixture);
        using var secondServer = Clients(fixture);
        var writer = Repository(firstServer);
        var reader = Repository(secondServer);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, writer, Normal, token);
        // Leases of one match are exclusive per game server, so the stale cleanup runs on a third server.
        using var cleanupServer = Clients(fixture);
        await using var staleCleanup = await Repository(cleanupServer).AcquireStateAsync(id, token);
        var match = Assert.IsAssignableFrom<MatchSession>(await writer.GetAsync(id, token));
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(player);
        match.RollDices(player);
        var request = Guid.NewGuid();
        fixture.DropCommitResponses(request);

        // Act
        var committed = await writer.PublishAsync(match, 1, request, token);
        fixture.DropCommitResponses(Guid.Empty);

        // Assert
        Assert.Equal(CacheOperationOutcome.Ok, committed.Outcome);
        Assert.Equal(2, committed.Revision);
        var deadline = Assert.Single(await ReadDeadlinesAsync(secondServer, id, token));
        Assert.Equal(TurnDeadlineAction.PlayTurn, deadline.Action);
        Assert.Equal(CacheOperationOutcome.Missing, (await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token)).Outcome);
        Assert.False(await Assert.IsAssignableFrom<IDistributedMatchSessionLease>(staleCleanup).TryAbandonLobbyAsync(null));
        Assert.Equal(id, (await reader.GetPlayersMatchAsync(player, token))!.Id);
        Assert.Equal(id, (await reader.GetPlayersMatchAsync(opponent, token))!.Id);
        Assert.Equal(CacheOperationOutcome.Conflict, (await fixture.CommandAsync(LobbyCommands.Release,
            new(player, Guid.NewGuid(), OtherId: id), null, token)).Outcome);

        await using var left = await writer.AcquireStateAsync(id, token);
        await using var right = await reader.AcquireStateAsync(id, token);
        var firstMove = left.Get()!.GetGameState(player).MoveSequences.First().Moves.First();
        left.Get()!.MoveCheckers(player, firstMove.From, firstMove.To);
        right.Get()!.MoveCheckers(player, firstMove.From, firstMove.To);
        var results = await Task.WhenAll(left.TryCommitAsync().AsTask(), right.TryCommitAsync().AsTask());
        Assert.Single(results, result => result);

        var current = Assert.IsAssignableFrom<MatchSession>(await reader.GetAsync(id, token));
        var state = current.Capture();
        Assert.Single(state.Games[0].Events, entry => entry.Type == HistoryEventType.Move);
        Assert.Equal(deadline, Assert.Single(await ReadDeadlinesAsync(secondServer, id, token)));
        Assert.Equal(CacheOperationOutcome.Conflict, (await writer.PublishAsync(current, 1, request, token)).Outcome);
        Assert.Equal(committed, await writer.PublishAsync(match, 1, request, token));
    }

    [Fact]
    public async Task FreshWorkerReplaysTheSameTerminalResultAfterAnInterruptedPublication()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub(withHistoricalStorage: true);
        await fixture.StartAsync(token);
        var ranked = Normal with { Mode = MatchModus.Ranked };
        Guid id;
        Guid gameId;
        Guid player;
        Guid opponent;
        using (var originalServer = Clients(fixture))
        {
            var writer = Repository(originalServer);
            (id, player, opponent) = await SaveJoinedMatchAsync(fixture, writer, ranked, token);
            await using var lease = await writer.AcquireStateAsync(id, token);
            var match = lease.Get()!;
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            gameId = match.StartMatch(player).Id;
            Assert.True(await lease.TryCommitAsync());
            match.ResignMatch(opponent);
            Assert.True(await lease.TryCommitAsync());
        }

        var messages = new SQSEvent { Records = [] };
        var queue = new Mock<IWorkQueueService>();
        queue.Setup(work => work.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()))
            .Callback((GameRecordContracts records, CancellationToken _) =>
            {
                var contract = new GameCompletedWorkContract { Records = [records.Player1, records.Player2] };
                RecordWork(LambdaFunctions.GameCompletedFunc, contract);
            });
        queue.Setup(work => work.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
            .Callback((MatchRecordContracts records, CancellationToken _) =>
            {
                var contract = new MatchCompletedWorkContract { Records = [records.Player1, records.Player2] };
                RecordWork(LambdaFunctions.MatchCompletedFunc, contract);
            });
        queue.Setup(work => work.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
            .Callback((MatchRecordContracts records, CancellationToken _) =>
            {
                var contract = new RatingUpdateWorkContract { Records = [records.Player1, records.Player2] };
                RecordWork(LambdaFunctions.PlayerRatingUpdatedFunc, contract);
            });
        queue.SetupSequence(work => work.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Simulated queue failure"))
            .Returns(Task.CompletedTask);

        // Act
        using var recoveredServer = Clients(fixture);
        var reader = Repository(recoveredServer);
        var pending = Assert.Single((await reader.ListPublicationsAsync(Guid.Empty, token)).Publications!);
        var activity = recoveredServer.GetRequiredService<WorkerActivityGate>();
        var worker = new DistSessionPublicationWorker(reader, queue.Object, activity);
        await worker.PublishPendingAsync(token);
        // The failed attempt keeps its claim until it lapses, so an immediate pass sends nothing.
        await worker.PublishPendingAsync(token);
        Assert.Equal(pending, Assert.Single((await reader.ListPublicationsAsync(Guid.Empty, token)).Publications!));
        Assert.Empty((await fixture.DispatchResultsAsync(messages)).BatchItemFailures);
        messages.Records.Clear();
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await worker.PublishPendingAsync(token);
        await worker.PublishPendingAsync(token);
        Assert.Empty((await fixture.DispatchResultsAsync(messages)).BatchItemFailures);
        Assert.Empty((await fixture.DispatchResultsAsync(messages)).BatchItemFailures);

        // Assert
        Assert.Equal(id, pending.MatchId);
        Assert.True(pending.MatchEnded);
        Assert.Null(await reader.GetPlayersMatchAsync(player, token));
        Assert.Null(await reader.GetPlayersMatchAsync(opponent, token));
        Assert.Null(await reader.GetAsync(id, token));
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, ranked, player, opponent, token));
        Assert.Empty((await reader.ListPublicationsAsync(Guid.Empty, token)).Publications!);
        queue.Verify(work => work.EnqueueGameResultAsync(It.Is<GameRecordContracts>(records =>
            records.Player1.Id == gameId && records.Player2.Id == gameId), It.IsAny<CancellationToken>()), Times.Exactly(2));
        queue.Verify(work => work.EnqueueMatchResultAsync(It.Is<MatchRecordContracts>(records =>
            records.Player1.Id == id && records.Player2.Id == id), It.IsAny<CancellationToken>()), Times.Exactly(2));
        queue.Verify(work => work.EnqueueStatProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        queue.Verify(work => work.EnqueueRatingProcessingAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Once);
        var game = new GameItem { Id = gameId, MatchId = id, Result = GameResult.Resign };
        var completedMatch = new MatchItem { Id = id, Result = MatchResult.Won };
        Assert.Equal(player, (await fixture.ReadAsync<GameItem>(id, game.SK, token))?.PlayerId);
        Assert.Equal(player, (await fixture.ReadAsync<MatchItem>(id, completedMatch.SK, token))?.PlayerId);
        await fixture.VerifyHistoricalItemAsync(game.PK, game.SK, token);
        await fixture.VerifyHistoricalItemAsync(completedMatch.PK, completedMatch.SK, token);
        foreach (var participant in new[] { player, opponent })
        {
            var key = new PlayerRatingItem { PlayerId = participant, Variant = ranked.Variant, Type = ranked.Type };
            var rating = await fixture.ReadAsync<PlayerRatingItem>(participant, key.SK, token);
            Assert.NotNull(rating);
            Assert.Equal(1, rating.MatchesPlayed);
            Assert.Equal(1, rating.Revision);
            await fixture.VerifyHistoricalItemAsync(key.PK, key.SK, token);
        }

        void RecordWork(string type, object contract)
        {
            var message = new SQSEvent.SQSMessage
            {
                MessageId = type,
                Body = Newtonsoft.Json.JsonConvert.SerializeObject(contract),
                MessageAttributes = new() { ["EVENT_TYPE"] = new() { DataType = "String", StringValue = type } }
            };
            messages.Records.Add(message);
        }
    }

    [Fact]
    public async Task WorkerDropsAResultAfterItsLastFailedAttempt()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var server = Clients(fixture);
        var repository = Repository(server);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        await using (var lease = await repository.AcquireStateAsync(id, token))
        {
            var match = lease.Get()!;
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            match.StartMatch(player);
            Assert.True(await lease.TryCommitAsync());
            match.ResignMatch(opponent);
            Assert.True(await lease.TryCommitAsync());
        }

        var queue = new Mock<IWorkQueueService>();
        queue.Setup(work => work.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Simulated queue failure"));
        var activity = server.GetRequiredService<WorkerActivityGate>();
        var worker = new DistSessionPublicationWorker(repository, queue.Object, activity);

        // Act
        for (var attempt = 1; attempt < DistSessionPublicationWorker.MaxAttempts; attempt++)
        {
            await worker.PublishPendingAsync(token);
            // A second pass while the claim is held must not add an attempt.
            await worker.PublishPendingAsync(token);
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var beforeLastAttempt = (await repository.ListPublicationsAsync(Guid.Empty, token)).Publications!;
        await worker.PublishPendingAsync(token);

        // Assert
        Assert.Equal(id, Assert.Single(beforeLastAttempt).MatchId);
        Assert.Empty((await repository.ListPublicationsAsync(Guid.Empty, token)).Publications!);
        queue.Verify(work => work.EnqueueGameResultAsync(It.IsAny<GameRecordContracts>(), It.IsAny<CancellationToken>()),
            Times.Exactly(DistSessionPublicationWorker.MaxAttempts));
        queue.Verify(work => work.EnqueueMatchResultAsync(It.IsAny<MatchRecordContracts>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LobbyLookupDoesNotRegisterConnectionsForPlayersOfOtherServers()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        // Passing event delivery registers the full game-server host, including the rating client matchmaking needs.
        using var services = Clients(fixture, new DeadlineDeliveryStub());
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        var matchmaking = services.GetRequiredService<IMatchmakingService>();
        var connections = services.GetRequiredService<IPlayerConnectionRepository>();

        // Act
        var lobby = await matchmaking.FindLobbyAsync(id, token);

        // Assert
        Assert.NotNull(lobby);
        Assert.Equal(new[] { player, opponent }.Order(), new[] { lobby.Player1.Id, lobby.Player2!.Id }.Order());
        Assert.Null(connections.Get(player));
        Assert.Null(connections.Get(opponent));
    }

    [Fact]
    public async Task ConsumingExpiredTimerDoesNotCancelItsDistributedWrite()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var (id, player, _) = await StartLocalTimerMatchAsync(fixture, services, repository, token);
        using var lifecycle = LocalTimerLifecycle(fixture, services, repository, out _, out var botRecovery);
        using var recovery = botRecovery;
        var current = await repository.GetAsync(id, token);
        var deadline = await lifecycle.RegisterTurnDeadlineAsync(current!, player);
        Assert.NotNull(deadline);
        using var generation = deadline.Token;
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        await lifecycle.HandleTurnTimeoutAsync(deadline, generation.Token);

        // Assert
        Assert.True(generation.IsCancellationRequested);
        var updated = await repository.GetAsync(id, token);
        Assert.Equal(GamePhase.GameOver, updated?.GetGameSession(1)?.Phase);
        await lifecycle.StopAsync(token);
    }

    [Fact]
    public async Task ExpiredGraceTimerLeavesTheDistributedAbsenceToTheDeadlineWorker()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var (id, player, _) = await StartLocalTimerMatchAsync(fixture, services, repository, token);
        using var lifecycle = LocalTimerLifecycle(fixture, services, repository, out var timers, out var botRecovery);
        using var recovery = botRecovery;
        using var generation = new CancellationTokenSource();
        var key = MatchLifecycleService.ConstructTokenKey(player, id, CancellationTokenCategory.Disconnect);
        timers.Store(key, generation);

        // Act
        var retained = await lifecycle.HandlePermanentDisconnectAsync(player, id, PlayerConnectionId, generation, generation.Token);

        // Assert
        // The in-memory timer only marks the absence; it neither keeps waiting nor changes the match.
        Assert.False(retained);
        var unchanged = await repository.GetAsync(id, token);
        Assert.NotNull(unchanged);
        Assert.Null(unchanged.EndedAt);
        await lifecycle.StopAsync(token);
    }

    private const string PlayerConnectionId = "one";

    private static async Task<(Guid MatchId, Guid Player, Guid Opponent)> StartLocalTimerMatchAsync(
        DistMatchmakingStub fixture, ServiceProvider services, DistMatchSessionRepository repository, CancellationToken token)
    {
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        var connections = services.GetRequiredService<IPlayerConnectionRepository>();
        connections.AddOrUpdate(player, PlayerConnectionId);
        connections.AddOrUpdate(opponent, "two");
        await using var lease = await repository.AcquireStateAsync(id, token);
        var match = lease.Get()!;
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(player);
        Assert.True(await lease.TryCommitAsync());
        return (id, player, opponent);
    }

    private static MatchLifecycleService LocalTimerLifecycle(DistMatchmakingStub fixture, ServiceProvider services,
        DistMatchSessionRepository repository, out LocalCancelTokenService timers, out BotTurnRecoveryService botRecovery)
    {
        // A lifecycle with in-memory timers over the distributed repository, as a game server runs it.
        timers = new LocalCancelTokenService();
        var connections = services.GetRequiredService<IPlayerConnectionRepository>();
        var registrations = new LocalTurnDeadlineRegistration(timers);
        var matchmaking = Mock.Of<IMatchmakingService>();
        var events = Mock.Of<IMatchEventDelivery>();
        var work = Mock.Of<IWorkQueueService>();
        var cleanup = new LobbyCleanupService(matchmaking, repository, connections, timers, events);
        botRecovery = new BotTurnRecoveryService(timers, fixture.Clock);
        var analysisWorker = services.GetRequiredService<AnalysisWorker>();
        return new MatchLifecycleService(timers, registrations, matchmaking, repository, cleanup, connections, work, events, fixture.Clock, botRecovery, analysisWorker);
    }

    [Fact]
    public async Task HubPausesAndRestoresDeadlinesAcrossDisconnectAndServerRestart()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        using var original = await fixture.StartGameServerAsync(token);
        await using var first = fixture.BuildHubConnection(original, player, id);
        await using var second = fixture.BuildHubConnection(original, opponent, id);
        await first.StartAsync(token);
        await second.StartAsync(token);
        await first.InvokeAsync(ServerCommands.JoinMatchCommand, id.ToString("D"), player.ToString("D"), token);
        await second.InvokeAsync(ServerCommands.JoinMatchCommand, id.ToString("D"), opponent.ToString("D"), token);
        for (var round = 0; round < 15 && (await repository.GetAsync(id, TestContext.Current.CancellationToken))?.StartedAt == null; round++)
        {
            await first.InvokeAsync(ServerCommands.StartMatchCommand, id.ToString("D"), token);
            if ((await repository.GetAsync(id, TestContext.Current.CancellationToken))?.StartedAt == null)
            {
                await second.InvokeAsync(ServerCommands.StartMatchCommand, id.ToString("D"), token);
            }
        }

        var started = await repository.GetAsync(id, TestContext.Current.CancellationToken);
        Assert.NotNull(started?.StartedAt);
        var startedGame = started.GetGameSession(1)!.Id;
        var originalDeadline = Assert.Single(await ReadDeadlinesAsync(services, id, token));

        // Act
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var disconnectSubscription = second.On<JsonElement>(ServerEventTypes.PlayerDisconnectedEvent, _ => disconnected.TrySetResult());
        await first.StopAsync(token);
        await disconnected.Task.WaitAsync(token);
        var absence = Assert.Single(await ReadDeadlinesAsync(services, id, token));
        Assert.Equal(TurnDeadlineAction.Reconnect, absence.Action);
        Assert.Equal(player, absence.PlayerId);

        await first.StartAsync(token);
        await first.InvokeAsync(ServerCommands.GameStateCommand, id.ToString("D"), token);
        var resumedDeadline = Assert.Single(await ReadDeadlinesAsync(services, id, token));
        Assert.NotEqual(originalDeadline.Generation, resumedDeadline.Generation);
        await fixture.StopGameServerAsync(original);
        Assert.Equal(resumedDeadline, Assert.Single(await ReadDeadlinesAsync(services, id, token)));

        using var restarted = await fixture.StartGameServerAsync(token);
        await using var reconnect = fixture.BuildHubConnection(restarted, player, id);
        var restored = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = reconnect.On<JsonElement>(ServerEventTypes.GameStateEvent, result =>
            restored.TrySetResult(result.GetProperty("payload").GetProperty("id").GetGuid()));
        await reconnect.StartAsync(token);
        await reconnect.InvokeAsync(ServerCommands.GameStateCommand, id.ToString("D"), token);
        Assert.Equal(startedGame, await restored.Task.WaitAsync(token));
        Assert.NotEqual(resumedDeadline.Generation, Assert.Single(await ReadDeadlinesAsync(services, id, token)).Generation);
        await reconnect.InvokeAsync(ServerCommands.ResignMatchCommand, id.ToString("D"), token);

        // Assert
        Assert.Null(await repository.GetAsync(id, TestContext.Current.CancellationToken));
        Assert.Null(await repository.GetPlayersMatchAsync(opponent, TestContext.Current.CancellationToken));
        Assert.Empty(await ReadDeadlinesAsync(services, id, token));
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task CommittedSnapshotMatchesBase64WirePayload()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var player = new PlayerConnection(Guid.NewGuid(), "first");
        var id = await CreateLobbyAsync(fixture, Normal, player.Id, Guid.NewGuid(), token);
        await using var lease = await Repository(services).AcquireStateAsync(id, token);
        var match = (MatchSession)await lease.GetOrCreateAsync(new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame));
        match.JoinSession(player);
        var state = match.Capture();
        var expected = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web));
        var command = new DistSessionCommand(id, 0, state, RequestId: Guid.NewGuid());

        // Act
        Assert.True(await lease.TryCommitAsync());
        var stored = await fixture.ReadAsync<MatchSessionRevisionItem>(id, new MatchSessionRevisionItem(id, 1, expected).SK, token);
        using var response = await fixture.Gateway.PostAsJsonAsync("/session/read", new DistSessionCommand(id), token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(token);

        // Assert
        Assert.Equal(expected, JsonSerializer.SerializeToElement(command, JsonSerializerOptions.Web).GetProperty("state").GetString());
        Assert.Equal(expected, stored!.Snapshot);
        Assert.Equal(expected, result.GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("""{"state":{}}""")]
    [InlineData("""{"state":"bad!"}""")]
    [InlineData("""{"history":{"events":[]}}""")]
    public void SessionCommandsRejectInvalidPayloadEncoding(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DistSessionCommand>(json, JsonSerializerOptions.Web));
    }

    [Fact]
    public void FullPageFitsItemAndBothGatewayEnvelopes()
    {
        // Arrange
        var chunk = new GameHistoryChunk(Enumerable.Repeat(new BoardEvent(HistoryEventType.Roll, true, [6, 6, 6, 6]),
            GameHistoryChunk.MaxEvents).ToArray(), new string('F', 64));
        var id = Guid.NewGuid();
        var hash = chunk.Address();
        var item = new SessionPageItem(id, hash, chunk.Next, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(chunk, JsonSerializerOptions.Web)));

        // Act
        var attributes = new SessionPageItemFactory().CreateItem(item);
        var itemBytes = attributes.Sum(pair => System.Text.Encoding.UTF8.GetByteCount(pair.Key + pair.Value.S));
        var request = JsonSerializer.Serialize(new DistSessionCommand(id, Hash: hash, History: chunk), JsonSerializerOptions.Web);
        var response = JsonSerializer.Serialize(new DistSessionResult(CacheOperationOutcome.Ok, History: chunk), JsonSerializerOptions.Web);

        // Assert
        Assert.True(itemBytes < 400 * 1024);
        foreach (var body in new[] { request, response })
        {
            using var document = JsonDocument.Parse(body);
            Assert.Equal(item.Data, document.RootElement.GetProperty("history").GetString());
            var envelope = JsonSerializer.SerializeToUtf8Bytes(new { body });
            Assert.True(envelope.Length < 6 * 1024 * 1024);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(body) < 10 * 1024 * 1024);
        }
    }

    private static ServiceProvider Clients(DistMatchmakingStub fixture, IDeadlineEventDelivery? events = null, IDiceServiceFactory? dice = null)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = "DISTRIBUTED",
            ["REPOSITORY:BASEURL"] = fixture.Gateway.BaseAddress!.AbsoluteUri
        }).Build();
        services.AddSingleton(dice ?? new DiceServiceFactory());
        services.AddSingleton<IGameSessionFactory, GameSessionFactory>();
        services.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>();
        services.AddMatchmakingServices(configuration, allowHttp: false, requireSignedRequests: true);
        services.AddSingleton<TimeProvider>(fixture.Clock);
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddAnalysisServices(configuration);
        if (events != null)
        {
            services.AddSingleton(events);
            services.AddSingleton<IMatchEventDelivery>(events);
            services.AddSingleton<ICancellationTokenService, LocalCancelTokenService>();
            services.AddSingleton<IRepositoryClient, SimpleRepositoryClient>();
            services.AddSingleton(Mock.Of<IWorkQueueService>());
            services.AddSingleton<LobbyCleanupService>();
            services.AddSingleton<BotTurnRecoveryService>();
            services.AddSingleton<MatchLifecycleService>();
        }

        return services.BuildServiceProvider();
    }

    private static DistMatchSessionRepository Repository(ServiceProvider services)
    {
        return Assert.IsType<DistMatchSessionRepository>(services.GetRequiredService<IMatchSessionRepository>());
    }

    private static readonly DistLobbyQueue Normal = new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame, BotLevel.Unknown);

    private static async Task<(Guid MatchId, Guid Player, Guid Opponent)> SaveJoinedMatchAsync(
        DistMatchmakingStub fixture, IMatchSessionRepository repository, DistLobbyQueue queue, CancellationToken token)
    {
        var player = new PlayerConnection(Guid.NewGuid(), "one");
        var opponent = new PlayerConnection(Guid.NewGuid(), "two");
        var id = await CreateLobbyAsync(fixture, queue, player.Id, opponent.Id, token);
        await using var lease = await repository.AcquireStateAsync(id, token);
        var match = await lease.GetOrCreateAsync(new(queue.Variant, queue.Mode, queue.Type, queue.BotLevel));
        match.JoinSession(player);
        match.JoinSession(opponent);
        Assert.True(await lease.TryCommitAsync());
        return (id, player.Id, opponent.Id);
    }

    private static async Task<Guid> CreateLobbyAsync(DistMatchmakingStub fixture, DistLobbyQueue queue, Guid first, Guid second, CancellationToken token)
    {
        var firstJoin = await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: queue), first, token);
        Assert.Equal(CacheOperationOutcome.Ok, firstJoin.Outcome);
        if (queue.Mode == MatchModus.Bot)
        {
            var matchId = firstJoin.Ticket!.MatchId!.Value;
            var lobby = await fixture.CommandAsync(LobbyCommands.Lobby, new(matchId), null, token);
            Assert.Equal(second, lobby.Lobby!.Second);
            return matchId;
        }

        var secondJoin = await fixture.CommandAsync(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: queue), second, token);
        Assert.Equal(CacheOperationOutcome.Ok, secondJoin.Outcome);
        var paired = await fixture.CommandAsync(LobbyCommands.Pair, new(firstJoin.Ticket!.Id, Guid.NewGuid(), OtherId: secondJoin.Ticket!.Id), null, token);
        Assert.Equal(CacheOperationOutcome.Ok, paired.Outcome);
        return paired.Lobby!.Id;
    }
}
