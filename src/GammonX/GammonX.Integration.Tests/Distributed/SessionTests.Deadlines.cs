using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Models;
using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(MatchModus.Normal, 60)]
    [InlineData(MatchModus.Ranked, 90)]
    public async Task LobbyAndSessionTransitionsPublishTheCorrespondingDeadlines(MatchModus mode, int seconds)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var writer = Clients(fixture);
        using var reader = Clients(fixture);
        var player = new PlayerConnection(Guid.NewGuid(), "first");
        var opponent = new PlayerConnection(Guid.NewGuid(), "second");
        var queue = Normal with { Mode = mode };
        var id = await CreateLobbyAsync(fixture, queue, player.Id, opponent.Id, token);
        await ChangePresenceAsync(writer, id, player.Id, Guid.CreateVersion7(), true, token);
        var firstJoin = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        await ChangePresenceAsync(writer, id, opponent.Id, Guid.CreateVersion7(), true, token);
        var joins = await ReadDeadlinesAsync(reader, id, token);
        Assert.Equal(2, joins.Length);
        Assert.Contains(firstJoin, joins);
        Assert.All(joins, join => AssertDeadline(join, TurnDeadlineAction.Join, 60));

        // Act and assert each committed transition from an independent reader.
        await using var lease = await Repository(writer).AcquireStateAsync(id, token);
        var key = new QueueKey(queue.Variant, queue.Mode, queue.Type);
        var match = await lease.GetOrCreateAsync(key);
        match.JoinSession(player);
        await lease.CommitAsync();
        Assert.Equal(opponent.Id, Assert.Single(await ReadDeadlinesAsync(reader, id, token)).PlayerId);

        match.JoinSession(opponent);
        await lease.CommitAsync();
        var opening = await ReadDeadlinesAsync(reader, id, token);
        Assert.Equal(2, opening.Length);
        Assert.All(opening, deadline => AssertDeadline(deadline, TurnDeadlineAction.StartMatch, seconds));

        match.Player1.AcceptNextGame();
        match.Player1.SetStartDiceRoll(4);
        await lease.CommitAsync();
        Assert.Equal(opening.Single(deadline => deadline.PlayerId == opponent.Id), Assert.Single(await ReadDeadlinesAsync(reader, id, token)));

        match.Player2.AcceptNextGame();
        match.Player1.SetStartDiceRoll(null);
        await lease.CommitAsync();
        var rerolls = await ReadDeadlinesAsync(reader, id, token);
        Assert.Equal(2, rerolls.Length);
        Assert.All(rerolls, deadline => Assert.DoesNotContain(opening, original => original.Generation == deadline.Generation));

        match.Player1.SetStartDiceRoll(6);
        await lease.CommitAsync();
        Assert.Equal(rerolls.Single(deadline => deadline.PlayerId == opponent.Id), Assert.Single(await ReadDeadlinesAsync(reader, id, token)));

        match.Player2.SetStartDiceRoll(3);
        var game = match.StartMatch(player.Id);
        await lease.CommitAsync();
        var turn = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        AssertDeadline(turn, TurnDeadlineAction.PlayTurn, seconds);
        Assert.Equal(game.Id, turn.GameId);
        Assert.Equal(game.TurnNumber, turn.TurnNumber);
        Assert.Equal(player.Id, turn.PlayerId);

        var cube = Assert.IsAssignableFrom<IDoubleCubeMatchSession>(match);
        cube.OfferDouble(player.Id);
        await lease.CommitAsync();
        var response = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        AssertDeadline(response, TurnDeadlineAction.RespondToCube, seconds);
        Assert.Equal(opponent.Id, response.PlayerId);
        cube.AcceptDouble(opponent.Id);
        await lease.CommitAsync();
        Assert.Equal(player.Id, Assert.Single(await ReadDeadlinesAsync(reader, id, token)).PlayerId);

        match.ResignGame(player.Id);
        await lease.CommitAsync();
        var acceptances = await ReadDeadlinesAsync(reader, id, token);
        Assert.Equal(2, acceptances.Length);
        Assert.All(acceptances, deadline => AssertDeadline(deadline, TurnDeadlineAction.AcceptNextGame, seconds));
        match.Player1.AcceptNextGame();
        await lease.CommitAsync();
        Assert.Equal(acceptances.Single(deadline => deadline.PlayerId == opponent.Id), Assert.Single(await ReadDeadlinesAsync(reader, id, token)));
        match.Player2.AcceptNextGame();
        var next = match.StartNextGame(opponent.Id);
        await lease.CommitAsync();
        Assert.Equal(next.Id, Assert.Single(await ReadDeadlinesAsync(reader, id, token)).GameId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingLobbyAlsoRemovesItsPreSessionJoinDeadline(bool viaLobbyApi)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var writer = Clients(fixture);
        using var reader = Clients(fixture);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        await ChangePresenceAsync(writer, id, player, Guid.CreateVersion7(), true, token);
        var join = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        Assert.Equal(TurnDeadlineAction.Join, join.Action);
        Assert.Null(await Repository(reader).GetAsync(id, token));

        // Act
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        var cutoff = fixture.Clock.GetUtcNow();
        if (viaLobbyApi)
        {
            var retire = new DistLobbyCommand(id, Guid.NewGuid(), Release: true, Until: cutoff);
            var result = await fixture.CommandAsync(LobbyCommands.Retire, retire, null, token);
            Assert.Equal(CacheOperationOutcome.Ok, result.Outcome);
        }
        else
        {
            await using var lease = (IDistributedMatchSessionLease)await Repository(writer).AcquireStateAsync(id, token);
            var fence = await ClaimExpiryAsync(writer, join, token);
            lease.RequireDeadline(fence);
            Assert.True(await lease.TryAbandonLobbyAsync(cutoff.UtcDateTime));
        }

        // Assert
        Assert.Empty(await ReadDeadlinesAsync(reader, id, token));
        var lobby = await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token);
        Assert.Equal(CacheOperationOutcome.Missing, lobby.Outcome);
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task DisconnectReplacesTurnDeadlinesWithAReconnectDeadlineAndReconnectFencesOldCallbacks()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var writer = Clients(fixture);
        using var reader = Clients(fixture);
        var repository = Repository(writer);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        var first = Guid.CreateVersion7();
        await ChangePresenceAsync(writer, id, player, first, true, token);
        await ChangePresenceAsync(reader, id, opponent, Guid.CreateVersion7(), true, token);
        await using (var lease = await repository.AcquireStateAsync(id, token))
        {
            var match = lease.Get()!;
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            match.StartMatch(player);
            await lease.CommitAsync();
        }

        var original = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        var originalFence = new SessionDeadlineFence(player, original.Generation);
        var claim = new SessionWarningClaim(Guid.NewGuid(), first);
        var warning = new DistSessionCommand(id, Deadline: originalFence, WarningClaim: claim);
        fixture.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(CacheOperationOutcome.Ok, (await SendSessionAsync(writer, SessionCommands.ClaimWarning, warning, token)).Outcome);
        Assert.Equal(CacheOperationOutcome.Ok, (await SendSessionAsync(writer, SessionCommands.RecordWarning, warning, token)).Outcome);
        Assert.True(Assert.Single(await ReadDeadlinesAsync(reader, id, token)).WarningSent);
        var sort = $"TURN#{player:N}";
        var row = await fixture.ReadAsync<TurnRegistrationItem>(id, sort, token);
        Assert.StartsWith($"{original.ExpiresAt.UtcTicks:D19}#", row!.GSI1SK);

        // Act
        var beforeDisconnect = fixture.Clock.GetUtcNow();
        await ChangePresenceAsync(writer, id, player, first, false, token);
        var afterDisconnect = fixture.Clock.GetUtcNow();
        var absence = Assert.Single(await ReadDeadlinesAsync(reader, id, token));
        AssertAbsence(absence, player, beforeDisconnect + TurnDeadlineRules.DisconnectGrace, afterDisconnect + TurnDeadlineRules.DisconnectGrace);
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        await ChangePresenceAsync(reader, id, opponent, Guid.CreateVersion7(), true, token);
        // The opponent's reconnect neither resumes the paused turn nor extends the absence.
        Assert.Equal(absence, Assert.Single(await ReadDeadlinesAsync(writer, id, token)));
        await ChangePresenceAsync(reader, id, player, Guid.CreateVersion7(), true, token);
        var resumed = Assert.Single(await ReadDeadlinesAsync(writer, id, token));
        var stalePresence = new SessionPresenceChange(player, first, false);
        var staleCommand = new DistSessionCommand(id, RequestId: Guid.NewGuid(), Presence: stalePresence);
        var rejected = await SendSessionAsync(writer, SessionCommands.UpdatePresence, staleCommand, token);
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        // Leases of one match are exclusive per game server, so the concurrent lease below uses another server.
        using var thirdServer = Clients(fixture);
        await using var oldTurn = (IDistributedMatchSessionLease)await repository.AcquireStateAsync(id, token);
        oldTurn.RequireDeadline(originalFence with { ExpiryClaimId = Guid.NewGuid() });

        // Assert
        Assert.NotEqual(original.Generation, resumed.Generation);
        Assert.False(resumed.WarningSent);
        Assert.Equal(CacheOperationOutcome.Conflict, rejected.Outcome);
        Assert.False(await oldTurn.TryRemoveAsync());
        Assert.Equal(resumed, Assert.Single(await ReadDeadlinesAsync(reader, id, token)));

        await using var current = (IDistributedMatchSessionLease)await Repository(thirdServer).AcquireStateAsync(id, token);
        var currentFence = await ClaimExpiryAsync(reader, resumed, token);
        current.RequireDeadline(currentFence);
        current.Get()!.ResignGame(player);
        Assert.True(await current.TryCommitAsync());
        var deadlines = await ReadDeadlinesAsync(reader, id, token);
        Assert.Equal(2, deadlines.Length);
        Assert.All(deadlines, deadline => AssertDeadline(deadline, TurnDeadlineAction.AcceptNextGame, 60));
    }

    [Fact]
    public async Task ExpiryTakeoverFencesThePreviousWorkerAtTheSameRevision()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var first = Clients(fixture);
        using var second = Clients(fixture);
        var player = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, Guid.NewGuid(), token);
        await ChangePresenceAsync(first, id, player, Guid.CreateVersion7(), true, token);
        var join = Assert.Single(await ReadDeadlinesAsync(first, id, token));
        fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        var original = await ClaimExpiryAsync(first, join, token);
        await using var stale = (IDistributedMatchSessionLease)await Repository(first).AcquireStateAsync(id, token);
        stale.RequireDeadline(original);

        // Act
        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        var replacement = await ClaimExpiryAsync(second, join, token);
        await using var current = (IDistributedMatchSessionLease)await Repository(second).AcquireStateAsync(id, token);
        current.RequireDeadline(replacement);

        // Assert
        Assert.False(await stale.TryAbandonLobbyAsync(expiredAtUtc: null));
        Assert.Equal(join, Assert.Single(await ReadDeadlinesAsync(second, id, token)));
        Assert.True(await current.TryAbandonLobbyAsync(expiredAtUtc: null));
        Assert.Empty(await ReadDeadlinesAsync(second, id, token));
    }

    [Fact]
    public async Task DirectBotMatchExcludesBotFromDurableDeadlines()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var player = new PlayerConnection(Guid.NewGuid(), "human");
        var bot = new PlayerConnection(WellKnownBotPlayers.GetBotPlayerId(BotLevel.Easy), WellKnownBotPlayers.ConnectionId);
        var queue = Normal with { Mode = MatchModus.Bot, BotLevel = BotLevel.Easy };
        var id = await CreateLobbyAsync(fixture, queue, player.Id, bot.Id, token);
        var key = new QueueKey(queue.Variant, queue.Mode, queue.Type, queue.BotLevel);
        await using var lease = await Repository(services).AcquireStateAsync(id, token);
        var match = await lease.GetOrCreateAsync(key);
        match.JoinSession(player);
        match.JoinSession(bot);

        // Act
        await lease.CommitAsync();
        var deadline = Assert.Single(await ReadDeadlinesAsync(services, id, token));
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(bot.Id);
        await lease.CommitAsync();

        // Assert
        Assert.Equal(player.Id, deadline.PlayerId);
        AssertDeadline(deadline, TurnDeadlineAction.StartMatch, 300);
        Assert.Empty(await ReadDeadlinesAsync(services, id, token));
    }

    private static async Task<SessionDeadlineFence> ClaimExpiryAsync(ServiceProvider services, SessionTurnDeadline deadline, CancellationToken token)
    {
        var fence = new SessionDeadlineFence(deadline.PlayerId, deadline.Generation, Guid.NewGuid());
        var command = new DistSessionCommand(deadline.MatchId, Deadline: fence);
        var claim = await SendSessionAsync(services, SessionCommands.ClaimExpiry, command, token);
        Assert.Equal(CacheOperationOutcome.Ok, claim.Outcome);
        return fence;
    }

    private static void AssertAbsence(SessionTurnDeadline deadline, Guid player, DateTimeOffset earliestExpiry, DateTimeOffset latestExpiry)
    {
        Assert.Equal(TurnDeadlineAction.Reconnect, deadline.Action);
        Assert.Equal(player, deadline.PlayerId);
        Assert.InRange(deadline.ExpiresAt, earliestExpiry, latestExpiry);
        // A disconnected player gets no warning; the registration is due at its expiry.
        Assert.True(deadline.WarningSent);
        Assert.Null(deadline.GameId);
    }

    private static void AssertDeadline(SessionTurnDeadline deadline, TurnDeadlineAction action, int seconds)
    {
        Assert.Equal(action, deadline.Action);
        Assert.Equal(TimeSpan.FromSeconds(seconds / 2.0), deadline.ExpiresAt - deadline.WarnAt);
        Assert.NotEqual(Guid.Empty, deadline.Generation);
    }

    private static async Task<SessionTurnDeadline[]> ReadDeadlinesAsync(ServiceProvider services, Guid matchId, CancellationToken token)
    {
        var command = new DistSessionCommand(matchId);
        var result = await SendSessionAsync(services, SessionCommands.ReadDeadlines, command, token);
        Assert.Equal(CacheOperationOutcome.Ok, result.Outcome);
        return result.Deadlines!;
    }

    private static async Task ChangePresenceAsync(ServiceProvider services, Guid matchId, Guid playerId, Guid generation, bool connected, CancellationToken token)
    {
        var presence = new SessionPresenceChange(playerId, generation, connected);
        var command = new DistSessionCommand(matchId, RequestId: Guid.NewGuid(), Presence: presence);
        var result = await SendSessionAsync(services, SessionCommands.UpdatePresence, command, token);
        Assert.Equal(CacheOperationOutcome.Ok, result.Outcome);
    }

    private static Task<DistSessionResult> SendSessionAsync(ServiceProvider services, string operation, DistSessionCommand command, CancellationToken token)
    {
        var client = services.GetRequiredKeyedService<IDistCacheClient>(typeof(SessionCommands));
        return client.SendAsync<DistSessionCommand, DistSessionResult>(operation, command, null, token);
    }
}
