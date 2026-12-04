using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Fact]
    public async Task AnyServerResolvesAnAbsenceAfterTheDisconnectedPlayersHostIsGone()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var originalHost = Clients(fixture);
        using var otherHost = Clients(fixture, new DeadlineDeliveryStub());
        var (id, player, opponent) = await StartTimedGameAsync(fixture, originalHost, token);
        var connection = Guid.CreateVersion7();
        await ChangePresenceAsync(originalHost, id, player, connection, true, token);
        await ChangePresenceAsync(originalHost, id, opponent, Guid.CreateVersion7(), true, token);
        // The original host records the disconnect and then stops; no in-memory grace timer survives it.
        await ChangePresenceAsync(originalHost, id, player, connection, false, token);
        var worker = DeadlineWorker(otherHost);

        // Act
        await worker.ProcessDueAsync(token);
        var beforeExpiry = await Repository(otherHost).GetAsync(id, token);
        fixture.Clock.Advance(TurnDeadlineRules.DisconnectGrace + TimeSpan.FromSeconds(1));
        await worker.ProcessDueAsync(token);

        // Assert
        Assert.NotNull(beforeExpiry);
        Assert.Null(beforeExpiry.EndedAt);
        Assert.Null(await Repository(otherHost).GetAsync(id, token));
        Assert.Empty(await ReadDeadlinesAsync(otherHost, id, token));
        var publication = Assert.Single((await Repository(otherHost).ListPublicationsAsync(Guid.Empty, token)).Publications!);
        Assert.True(publication.MatchEnded);
        // Both reservations were released, so the players can queue again.
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task ConflictingAbsenceResolutionIsRetriedWithAFreshLease()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var originalHost = Clients(fixture);
        using var competingHost = Clients(fixture);
        using var workerHost = Clients(fixture, new DeadlineDeliveryStub());
        var (id, player, opponent) = await StartTimedGameAsync(fixture, originalHost, token);
        var connection = Guid.CreateVersion7();
        await ChangePresenceAsync(originalHost, id, player, connection, true, token);
        await ChangePresenceAsync(originalHost, id, opponent, Guid.CreateVersion7(), true, token);
        await ChangePresenceAsync(originalHost, id, player, connection, false, token);
        var competingCommits = 0;
        // Another server commits the player's late roll while the first resolution attempt is in flight.
        fixture.BeforeTimeoutCommit = async cancellation =>
        {
            if (Interlocked.Increment(ref competingCommits) != 1)
            {
                return;
            }

            await using var lease = await Repository(competingHost).AcquireStateAsync(id, cancellation);
            lease.Get()!.RollDices(player);
            await lease.CommitAsync();
        };
        fixture.Clock.Advance(TurnDeadlineRules.DisconnectGrace + TimeSpan.FromSeconds(1));

        // Act
        await DeadlineWorker(workerHost).ProcessDueAsync(token);

        // Assert
        Assert.True(Volatile.Read(ref competingCommits) >= 2);
        Assert.Null(await Repository(workerHost).GetAsync(id, token));
        var publication = Assert.Single((await Repository(workerHost).ListPublicationsAsync(Guid.Empty, token)).Publications!);
        Assert.True(publication.MatchEnded);
    }

    [Fact]
    public async Task BothAbsencesEndTheMatchWithoutAResultOnceBothHaveExpired()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var host = Clients(fixture);
        using var workerHost = Clients(fixture, new DeadlineDeliveryStub());
        var (id, player, opponent) = await StartTimedGameAsync(fixture, host, token);
        var playerConnection = Guid.CreateVersion7();
        var opponentConnection = Guid.CreateVersion7();
        await ChangePresenceAsync(host, id, player, playerConnection, true, token);
        await ChangePresenceAsync(host, id, opponent, opponentConnection, true, token);
        await ChangePresenceAsync(host, id, player, playerConnection, false, token);
        fixture.Clock.Advance(TimeSpan.FromSeconds(20));
        await ChangePresenceAsync(host, id, opponent, opponentConnection, false, token);
        var worker = DeadlineWorker(workerHost);

        // Act
        // The player's absence has expired, but the opponent is still inside their grace period: wait for them.
        fixture.Clock.Advance(TimeSpan.FromSeconds(15));
        await worker.ProcessDueAsync(token);
        var whileWaiting = await Repository(workerHost).GetAsync(id, token);
        var deadlinesWhileWaiting = await ReadDeadlinesAsync(workerHost, id, token);
        fixture.Clock.Advance(TimeSpan.FromSeconds(20));
        await worker.ProcessDueAsync(token);

        // Assert
        Assert.NotNull(whileWaiting);
        Assert.Null(whileWaiting.EndedAt);
        Assert.Equal(2, deadlinesWhileWaiting.Length);
        Assert.All(deadlinesWhileWaiting, deadline => Assert.Equal(TurnDeadlineAction.Reconnect, deadline.Action));
        Assert.Null(await Repository(workerHost).GetAsync(id, token));
        Assert.Empty(await ReadDeadlinesAsync(workerHost, id, token));
        // Without a winner there is no rated result to publish.
        Assert.Empty((await Repository(workerHost).ListPublicationsAsync(Guid.Empty, token)).Publications!);
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task ReconnectDeadlineUsesTheRemainingGraceAndCannotBeRescuedAfterItExpires()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var host = Clients(fixture);
        var (id, player, opponent) = await StartTimedGameAsync(fixture, host, token);
        var first = Guid.CreateVersion7();
        await ChangePresenceAsync(host, id, player, first, true, token);
        await ChangePresenceAsync(host, id, opponent, Guid.CreateVersion7(), true, token);
        var remainingGrace = TimeSpan.FromSeconds(10);

        // Act
        // Lambda answers invalid input with HTTP 400, which the cache client raises as an ArgumentException.
        var connectWithGrace = new SessionPresenceChange(player, Guid.CreateVersion7(), true, remainingGrace);
        var invalidConnect = await Record.ExceptionAsync(() => SendPresenceAsync(host, id, connectWithGrace, token));
        var tooLong = TurnDeadlineRules.DisconnectGrace + TimeSpan.FromSeconds(1);
        var disconnectWithTooMuchGrace = new SessionPresenceChange(player, first, false, tooLong);
        var invalidGrace = await Record.ExceptionAsync(() => SendPresenceAsync(host, id, disconnectWithTooMuchGrace, token));
        var beforeDisconnect = fixture.Clock.GetUtcNow();
        var shortened = await SendPresenceAsync(host, id, new SessionPresenceChange(player, first, false, remainingGrace), token);
        var afterDisconnect = fixture.Clock.GetUtcNow();
        var shortAbsence = Assert.Single(await ReadDeadlinesAsync(host, id, token));
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        var second = Guid.CreateVersion7();
        var timelyReconnect = await SendPresenceAsync(host, id, new SessionPresenceChange(player, second, true), token);
        var afterReconnect = Assert.Single(await ReadDeadlinesAsync(host, id, token));
        await ChangePresenceAsync(host, id, player, second, false, token);
        fixture.Clock.Advance(TurnDeadlineRules.DisconnectGrace + TimeSpan.FromSeconds(1));
        var lateReconnect = await SendPresenceAsync(host, id, new SessionPresenceChange(player, Guid.CreateVersion7(), true), token);

        // Assert
        Assert.IsType<ArgumentException>(invalidConnect);
        Assert.IsType<ArgumentException>(invalidGrace);
        Assert.Equal(CacheOperationOutcome.Ok, shortened.Outcome);
        AssertAbsence(shortAbsence, player, beforeDisconnect + remainingGrace, afterDisconnect + remainingGrace);
        Assert.Equal(CacheOperationOutcome.Ok, timelyReconnect.Outcome);
        Assert.Equal(TurnDeadlineAction.PlayTurn, afterReconnect.Action);
        Assert.Equal(CacheOperationOutcome.Conflict, lateReconnect.Outcome);
        var stillAbsent = Assert.Single(await ReadDeadlinesAsync(host, id, token));
        Assert.Equal(TurnDeadlineAction.Reconnect, stillAbsent.Action);
    }

    [Fact]
    public async Task DelayedConnectFromAReplacedSocketIsRejected()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var host = Clients(fixture);
        var player = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, Guid.NewGuid(), token);
        var replacedAt = DateTimeOffset.UtcNow;
        var replaced = Guid.CreateVersion7(replacedAt);
        var current = Guid.CreateVersion7(replacedAt.AddSeconds(1));
        await ChangePresenceAsync(host, id, player, current, true, token);

        // Act
        var delayedConnect = await SendPresenceAsync(host, id, new SessionPresenceChange(player, replaced, true), token);
        // Lambda answers invalid input with HTTP 400, which the cache client raises as an ArgumentException.
        var unorderedConnect = await Record.ExceptionAsync(() => SendPresenceAsync(host, id, new SessionPresenceChange(player, Guid.NewGuid(), true), token));
        var currentDisconnect = await SendPresenceAsync(host, id, new SessionPresenceChange(player, current, false), token);

        // Assert
        Assert.Equal(CacheOperationOutcome.Conflict, delayedConnect.Outcome);
        Assert.IsType<ArgumentException>(unorderedConnect);
        Assert.Equal(CacheOperationOutcome.Ok, currentDisconnect.Outcome);
        Assert.Equal(TurnDeadlineAction.Reconnect, Assert.Single(await ReadDeadlinesAsync(host, id, token)).Action);
    }

    private static Task<DistSessionResult> SendPresenceAsync(ServiceProvider services, Guid matchId, SessionPresenceChange presence,
        CancellationToken token)
    {
        var command = new DistSessionCommand(matchId, RequestId: Guid.NewGuid(), Presence: presence);
        return SendSessionAsync(services, SessionCommands.UpdatePresence, command, token);
    }
}
