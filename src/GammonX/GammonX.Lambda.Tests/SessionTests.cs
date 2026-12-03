using System.Net.Http.Json;
using System.Text.Json;

using GammonX.Engine.Extensions;
using GammonX.Engine.History;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Services;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using GammonX.DynamoDb.Items;

using Xunit;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Lambda.Tests;

public sealed class SessionTests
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
        var dice = Moq.Mock.Of<IDiceService>(service => service.Roll(2, 6) == new[] { 1, 2 });
        var games = new GameSessionFactory(Moq.Mock.Of<IDiceServiceFactory>(factory => factory.Create(DiceServiceType.Crypto) == dice));
        var memory = new LocalMatchSessionRepository(new MatchSessionFactory(games));
        var id = Guid.NewGuid();
        await using var lease = await memory.AcquireStateAsync(id, token);
        var match = (MatchSession)lease.Create(new(variant, MatchModus.Normal, MatchType.SevenPointGame));
        var human = new PlayerConnection(Guid.NewGuid(), "private-handle");
        var bot = new PlayerConnection(Guid.NewGuid(), WellKnownBotPlayers.ConnectionId);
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
        Assert.True(await writer.PublishAsync(local, 1, token));
        using var freshServices = Clients(fixture);
        var loaded = (MatchSession)(await Repository(freshServices).GetAsync(id))!;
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
        var match = new BackgammonMatchSession(Guid.NewGuid(),
            new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame), games);
        match.JoinSession(new PlayerConnection(Guid.NewGuid(), "one"));
        match.JoinSession(new PlayerConnection(Guid.NewGuid(), "two"));
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(match.Player1.Id);
        match.OfferDouble(match.Player1.Id);
        var writer = Repository(services);
        Assert.True(await writer.PublishAsync(match, 1, token));

        // Act
        using var freshServices = Clients(fixture);
        var restored = (BackgammonMatchSession)(await Repository(freshServices).GetAsync(match.Id))!;
        restored.AcceptDouble(restored.Player2.Id);
        match.AcceptDouble(match.Player2.Id);

        // Assert
        Assert.Equal(JsonSerializer.Serialize(match.Capture()), JsonSerializer.Serialize(restored.Capture()));
        Assert.False(await writer.PublishAsync(restored, 1, token));
        restored.ResignGame(restored.Player2.Id);
        restored.Player1.AcceptNextGame();
        restored.Player2.AcceptNextGame();
        Assert.True(await writer.PublishAsync(restored, 2, token));
        var next = (await Repository(services).GetAsync(match.Id))!;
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
        var id = Guid.NewGuid();
        using var services = Clients(fixture);
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        IMatchSessionRepository repository = Repository(services);
        await using var lease = await repository.AcquireStateAsync(id, token);
        var match = await lease.GetOrCreateAsync(new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame));
        match.JoinSession(new PlayerConnection(Guid.NewGuid(), "one"));
        match.JoinSession(new PlayerConnection(Guid.NewGuid(), "two"));
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(match.Player1.Id);
        Assert.True(await lease.CommitAsync());
        var original = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        var missing = new string('A', 64);
        var chunk = new GameHistoryChunk([new(HistoryEventType.Roll, true, [1, 2])], missing);
        original.State!.Games[0].HistoryHead = chunk.Address();

        // Act
        var stage = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, new(id, Hash: chunk.Address(), History: chunk), null, token);
        var publish = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Commit, new(id, 2, original.State), null, token);

        // Assert
        Assert.Equal(CacheOperationOutcome.Missing, stage.Outcome);
        Assert.Equal(CacheOperationOutcome.Missing, publish.Outcome);
        Assert.Equal(1, (await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token)).Revision);
        Assert.Equal(1, repository.Count);
        Assert.Equal(id, (await repository.GetPlayersMatchAsync(match.Player1.Id))!.Id);
        Assert.True(await lease.TryRemoveAsync());
        Assert.Null(await repository.GetAsync(id));
        Assert.Null(await repository.GetPlayersMatchAsync(match.Player1.Id));
        Assert.Equal(0, repository.Count);
    }

    [Fact]
    public async Task RemovalFencesStaleCommitsAndCanBeReplayedWithoutRemovingANewerSession()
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
        var id = Guid.NewGuid();
        var key = new QueueKey(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame);
        var player = new PlayerConnection(Guid.NewGuid(), "first");
        await using var owner = await writer.AcquireStateAsync(id, token);
        (await owner.GetOrCreateAsync(key)).JoinSession(player);
        Assert.True(await owner.CommitAsync());
        await using var stale = await reader.AcquireStateAsync(id, token);

        // Act
        Assert.True(await owner.TryRemoveAsync());
        var replay = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, new(id, 1), null, token);

        // Assert
        Assert.Equal(CacheOperationOutcome.Ok, replay.Outcome);
        Assert.False(await stale.CommitAsync());
        Assert.Null(await reader.GetAsync(id));
        Assert.Null(await reader.GetPlayersMatchAsync(player.Id));
        Assert.Equal(0, reader.Count);

        await using var fresh = await reader.AcquireStateAsync(id, token);
        (await fresh.GetOrCreateAsync(key)).JoinSession(player);
        Assert.True(await fresh.CommitAsync());
        var late = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, new(id, 1), null, token);
        Assert.Equal(CacheOperationOutcome.Conflict, late.Outcome);
        Assert.False(await stale.CommitAsync());
        Assert.Equal(id, (await reader.GetPlayersMatchAsync(player.Id))!.Id);
        Assert.Equal(1, reader.Count);
    }

    [Fact]
    public async Task CommittedSnapshotMatchesBase64WirePayload()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var id = Guid.NewGuid();
        await using var lease = await Repository(services).AcquireStateAsync(id, token);
        var match = (MatchSession)await lease.GetOrCreateAsync(new(MatchVariant.Backgammon, MatchModus.Normal, MatchType.SevenPointGame));
        var state = match.Capture();
        var expected = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web));
        var command = new DistSessionCommand(id, 1, state);

        // Act
        Assert.True(await lease.CommitAsync());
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

    private static ServiceProvider Clients(DistMatchmakingStub fixture)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GAME_SERVICE:CACHE_TYPE"] = "DISTRIBUTED",
            ["REPOSITORY:BASEURL"] = fixture.Gateway.BaseAddress!.AbsoluteUri
        }).Build();
        services.AddSingleton<IDiceServiceFactory, DiceServiceFactory>();
        services.AddSingleton<GameSessionFactory>();
        services.AddSingleton<IPlayerConnectionRepository, LocalPlayerConnectionRepository>();
        services.AddMatchmakingServices(configuration);
        return services.BuildServiceProvider();
    }

    private static DistMatchSessionRepository Repository(ServiceProvider services)
    {
        return Assert.IsType<DistMatchSessionRepository>(services.GetRequiredKeyedService<IMatchSessionRepository>("DISTRIBUTED"));
    }
}
