using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server;
using GammonX.Server.Contracts;
using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Fact]
    public async Task JoinDeadlineSurvivesHostStopsBeforeWarningAndBeforeExpiry()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var generation = Guid.CreateVersion7();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        using var initialHost = Clients(fixture, new DeadlineDeliveryStub());
        await ChangePresenceAsync(initialHost, id, player, generation, true, token);
        var initial = DeadlineWorker(initialHost);
        await initial.StartAsync(token);
        var deadline = Assert.Single(await ReadDeadlinesAsync(initialHost, id, token));

        // Act
        await initial.StopAsync(token);
        var warning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new DeadlineDeliveryStub(player, generation, warning);
        using var warningHost = Clients(fixture, events);
        var warningWorker = DeadlineWorker(warningHost);
        await warningWorker.StartAsync(token);
        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        var payload = await warning.Task.WaitAsync(token);
        while (!Assert.Single(await ReadDeadlinesAsync(warningHost, id, token)).WarningSent)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
        }
        await warningWorker.StopAsync(token);

        using var expiryHost = Clients(fixture, new DeadlineDeliveryStub());
        fixture.Clock.Advance(TimeSpan.FromSeconds(30));
        await DeadlineWorker(expiryHost).ProcessDueAsync(token);

        // Assert
        Assert.Equal(deadline.Generation, payload.EventId);
        Assert.Equal(deadline.ExpiresAt.UtcDateTime, payload.TurnExpiration);
        Assert.Empty(await ReadDeadlinesAsync(expiryHost, id, token));
        Assert.Equal(CacheOperationOutcome.Missing, (await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token)).Outcome);
    }

    [Fact]
    public async Task InterruptedWarningIsReclaimedWithTheSameIdentityAndOriginalJoinExpiry()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var generation = Guid.CreateVersion7();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        var firstWarning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondWarning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEvents = new DeadlineDeliveryStub(player, generation, firstWarning, interrupt: true);
        var secondEvents = new DeadlineDeliveryStub(player, generation, secondWarning);
        using var first = Clients(fixture, firstEvents);
        using var second = Clients(fixture, secondEvents);
        await ChangePresenceAsync(first, id, player, generation, true, token);
        var deadline = Assert.Single(await ReadDeadlinesAsync(second, id, token));
        var original = DeadlineWorker(first);
        var recovery = DeadlineWorker(second);

        // Act
        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        await original.StartAsync(token);
        var interrupted = await firstWarning.Task.WaitAsync(token);
        await recovery.ProcessDueAsync(token);
        Assert.False(secondWarning.Task.IsCompleted);
        await original.StopAsync(token);
        Assert.False(Assert.Single(await ReadDeadlinesAsync(second, id, token)).WarningSent);

        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        await recovery.ProcessDueAsync(token);
        var delivered = await secondWarning.Task.WaitAsync(token);
        var acknowledged = Assert.Single(await ReadDeadlinesAsync(second, id, token));
        Assert.True(acknowledged.WarningSent);
        fixture.Clock.Advance(TimeSpan.FromSeconds(24));
        await recovery.ProcessDueAsync(token);

        // Assert
        Assert.Equal(deadline.Generation, interrupted.EventId);
        Assert.Equal(interrupted.EventId, delivered.EventId);
        Assert.Equal(deadline.ExpiresAt.UtcDateTime, interrupted.TurnExpiration);
        Assert.Equal(interrupted.TurnExpiration, delivered.TurnExpiration);
        Assert.Equal(deadline.ExpiresAt, acknowledged.ExpiresAt);
        Assert.Empty(await ReadDeadlinesAsync(second, id, token));
        Assert.Equal(CacheOperationOutcome.Missing, (await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token)).Outcome);
        Assert.NotEqual(id, await CreateLobbyAsync(fixture, Normal, player, opponent, token));
    }

    [Fact]
    public async Task TwoLateWorkersFinishOneGameAfterTheOriginalWorkerStopsDuringCommit()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var events = new DeadlineDeliveryStub();
        using var originalHost = Clients(fixture, events);
        using var leftHost = Clients(fixture, events);
        using var rightHost = Clients(fixture, events);
        var (id, _, _) = await StartTimedGameAsync(fixture, originalHost, token);
        var deadline = Assert.Single(await ReadDeadlinesAsync(leftHost, id, token));
        var atCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforeTimeoutCommit = cancellation =>
        {
            atCommit.TrySetResult();
            return block.Task.WaitAsync(cancellation);
        };

        // Act
        fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        var original = DeadlineWorker(originalHost);
        await original.StartAsync(token);
        await atCommit.Task.WaitAsync(token);
        await original.StopAsync(token);
        var beforeRecovery = await Repository(leftHost).GetAsync(id, TestContext.Current.CancellationToken);
        Assert.NotEqual(GamePhase.GameOver, beforeRecovery!.GetGameSession(1)!.Phase);
        Assert.Equal(deadline, Assert.Single(await ReadDeadlinesAsync(leftHost, id, token)));

        var reads = fixture.SessionReads;
        await DeadlineWorker(leftHost).ProcessDueAsync(token);
        Assert.Equal(reads, fixture.SessionReads);

        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        var recoveryAtCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commits = 0;
        fixture.BeforeTimeoutCommit = cancellation =>
        {
            Interlocked.Increment(ref commits);
            recoveryAtCommit.TrySetResult();
            return release.Task.WaitAsync(cancellation);
        };
        var left = DeadlineWorker(leftHost).ProcessDueAsync(token);
        var right = DeadlineWorker(rightHost).ProcessDueAsync(token);
        try
        {
            await recoveryAtCommit.Task.WaitAsync(token);
            await Task.WhenAny(left, right).WaitAsync(token);
            Assert.Equal(reads + 1, fixture.SessionReads);
            Assert.Equal(1, Volatile.Read(ref commits));
        }
        finally
        {
            release.TrySetResult();
        }
        await Task.WhenAll(left, right);

        // Assert
        var finished = await Repository(rightHost).GetAsync(id, TestContext.Current.CancellationToken);
        Assert.Equal(GamePhase.GameOver, finished!.GetGameSession(1)!.Phase);
        var remaining = await ReadDeadlinesAsync(rightHost, id, token);
        Assert.Equal(2, remaining.Length);
        Assert.All(remaining, next =>
        {
            Assert.Equal(TurnDeadlineAction.AcceptNextGame, next.Action);
            Assert.NotEqual(deadline.Generation, next.Generation);
        });
        var resultPage = await Repository(leftHost).ListPublicationsAsync(Guid.Empty, token);
        var result = Assert.Single(resultPage.Publications!);
        Assert.Equal(id, result.MatchId);
        Assert.Equal(1, result.GameRound);
        Assert.Equal(0, events.WarningLookups);
    }

    [Fact]
    public async Task FailedExpiryReleasesItsClaimForTheNextScan()
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var host = Clients(fixture, new DeadlineDeliveryStub());
        var (id, _, _) = await StartTimedGameAsync(fixture, host, token);
        var deadline = Assert.Single(await ReadDeadlinesAsync(host, id, token));
        var failCommits = true;
        fixture.BeforeTimeoutCommit = _ =>
        {
            if (failCommits)
            {
                throw new InvalidOperationException("Simulated cache failure.");
            }

            return Task.CompletedTask;
        };
        var worker = DeadlineWorker(host);
        fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        await worker.ProcessDueAsync(token);
        var afterFailure = await Repository(host).GetAsync(id, token);
        var pending = Assert.Single(await ReadDeadlinesAsync(host, id, token));

        // Act
        failCommits = false;
        // The clock stays put: a claim that was not released would stay hidden for the takeover interval.
        await worker.ProcessDueAsync(token);

        // Assert
        Assert.NotEqual(GamePhase.GameOver, afterFailure!.GetGameSession(1)!.Phase);
        Assert.Equal(deadline, pending);
        var finished = await Repository(host).GetAsync(id, token);
        Assert.Equal(GamePhase.GameOver, finished!.GetGameSession(1)!.Phase);
        Assert.All(await ReadDeadlinesAsync(host, id, token), next => Assert.NotEqual(deadline.Generation, next.Generation));
    }

    [Theory]
    [InlineData("end turn")]
    [InlineData("disconnect")]
    [InlineData("move")]
    public async Task TimeoutRetriesOnlyWhileTheCurrentObligationRemains(string concurrentCommand)
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var first = Clients(fixture, new DeadlineDeliveryStub());
        using var second = Clients(fixture);
        var (id, player, opponent) = await StartTimedGameAsync(fixture, first, token);
        var connection = Guid.CreateVersion7();
        await ChangePresenceAsync(second, id, player, connection, true, token);
        var deadline = Assert.Single(await ReadDeadlinesAsync(first, id, token));
        var atCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforeTimeoutCommit = cancellation =>
        {
            atCommit.TrySetResult();
            return releaseCommit.Task.WaitAsync(cancellation);
        };

        // Act
        fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        var stale = DeadlineWorker(first).ProcessDueAsync(token);
        await atCommit.Task.WaitAsync(token);
        if (concurrentCommand == "disconnect")
        {
            await ChangePresenceAsync(second, id, player, connection, false, token);
        }
        else
        {
            await using var lease = await Repository(second).AcquireStateAsync(id, token);
            var match = lease.Get()!;
            match.RollDices(player);
            var move = match.GetGameState(player).MoveSequences.First().Moves.First();
            match.MoveCheckers(player, move.From, move.To);
            if (concurrentCommand == "end turn")
            {
                while (!match.CanEndTurn(player))
                {
                    move = match.GetGameState(player).MoveSequences.First().Moves.First();
                    match.MoveCheckers(player, move.From, move.To);
                }
                match.EndTurn(player);
            }
            await lease.CommitAsync();
        }
        releaseCommit.TrySetResult();
        await stale;

        // Assert
        var current = await Repository(second).GetAsync(id, TestContext.Current.CancellationToken);
        var resultPage = await Repository(second).ListPublicationsAsync(Guid.Empty, token);
        if (concurrentCommand == "move")
        {
            Assert.Equal(GamePhase.GameOver, current!.GetGameSession(1)!.Phase);
            Assert.Single(resultPage.Publications!);
            return;
        }

        Assert.NotEqual(GamePhase.GameOver, current!.GetGameSession(1)!.Phase);
        var registrations = await ReadDeadlinesAsync(second, id, token);
        if (concurrentCommand == "disconnect")
        {
            // The paused turn is replaced by the disconnected player's reconnect deadline.
            var absence = Assert.Single(registrations);
            Assert.Equal(TurnDeadlineAction.Reconnect, absence.Action);
            Assert.Equal(player, absence.PlayerId);
        }
        else
        {
            var next = Assert.Single(registrations);
            Assert.Equal(opponent, next.PlayerId);
            Assert.NotEqual(deadline.Generation, next.Generation);
        }
        Assert.Empty(resultPage.Publications!);
    }

    [Theory]
    [InlineData(3600)]
    [InlineData(-3600)]
    public async Task WorkerUsesRepositoryTimeForWarningsAndExpiry(int clockOffsetSeconds)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var player = Guid.NewGuid();
        var connection = Guid.CreateVersion7();
        var warning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new DeadlineDeliveryStub(player, connection, warning);
        using var host = Clients(fixture, events);
        var id = await CreateLobbyAsync(fixture, Normal, player, Guid.NewGuid(), token);
        await ChangePresenceAsync(host, id, player, connection, true, token);
        var localClock = new DistMatchmakingStub.AdjustableClock();
        localClock.Advance(TimeSpan.FromSeconds(clockOffsetSeconds));
        var worker = ActivatorUtilities.CreateInstance<DistTurnDeadlineWorker>(host, localClock);
        var reads = fixture.SessionReads;

        // Act
        await worker.ProcessDueAsync(token);
        Assert.Equal(0, events.WarningLookups);
        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        await worker.ProcessDueAsync(token);
        Assert.True(warning.Task.IsCompletedSuccessfully);
        Assert.True(Assert.Single(await ReadDeadlinesAsync(host, id, token)).WarningSent);
        await worker.ProcessDueAsync(token);
        Assert.Equal(reads, fixture.SessionReads);

        fixture.Clock.Advance(TimeSpan.FromSeconds(30));
        await worker.ProcessDueAsync(token);

        // Assert
        Assert.Equal(reads + 1, fixture.SessionReads);
        Assert.Empty(await ReadDeadlinesAsync(host, id, token));
    }

    [Fact]
    public async Task DueDiscoveryPagesAcrossRegistrationsWithTheSameCutoff()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var expected = new List<Guid>();
        for (var index = 0; index < 17; index++)
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var id = await CreateLobbyAsync(fixture, Normal, first, second, token);
            await ChangePresenceAsync(services, id, first, Guid.CreateVersion7(), true, token);
            await ChangePresenceAsync(services, id, second, Guid.CreateVersion7(), true, token);
            expected.Add(first);
            expected.Add(second);
        }

        // Act
        fixture.Clock.Advance(TimeSpan.FromSeconds(31));
        var query = new DistSessionCommand();
        var firstPage = await SendSessionAsync(services, SessionCommands.DueDeadlines, query, token);
        Assert.NotNull(firstPage.Cursor);
        var cutoff = Assert.IsType<DateTimeOffset>(firstPage.AsOf);
        var next = query with { DueThrough = cutoff, Cursor = firstPage.Cursor };
        var secondPage = await SendSessionAsync(services, SessionCommands.DueDeadlines, next, token);

        // Assert
        Assert.Equal(32, firstPage.Deadlines!.Length);
        Assert.Null(secondPage.Cursor);
        var players = firstPage.Deadlines.Concat(secondPage.Deadlines!).Select(deadline => deadline.PlayerId);
        Assert.Equal(expected.Order(), players.Order());
        var mismatched = next with { DueThrough = cutoff.AddTicks(-1) };
        await Assert.ThrowsAsync<ArgumentException>(() => SendSessionAsync(services, SessionCommands.DueDeadlines, mismatched, token));
        // Lambda answers an unreadable or inconsistent cursor with HTTP 400, which the cache client raises as an ArgumentException.
        var futureDue = new { Cutoff = cutoff.UtcTicks, Due = cutoff.UtcTicks + 1, MatchId = Guid.NewGuid(), PlayerId = Guid.NewGuid() };
        var tampered = new[]
        {
            "not base64!",
            Convert.ToBase64String("not json"u8.ToArray()),
            Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(futureDue))
        };
        foreach (var cursor in tampered)
        {
            var tamperedPage = next with { Cursor = cursor };
            await Assert.ThrowsAsync<ArgumentException>(() => SendSessionAsync(services, SessionCommands.DueDeadlines, tamperedPage, token));
        }
    }

    [Fact]
    public async Task LobbyExpiryDiscoveryPagesAcrossAllShards()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var expiresAt = fixture.Clock.GetUtcNow();
        var factory = new LobbyItemFactory();
        var expected = Enumerable.Range(0, 40).Select(ShardedId).ToArray();
        var items = new List<Dictionary<string, AttributeValue>>();
        foreach (var id in expected)
        {
            var lobby = new LobbyItem(id, Guid.NewGuid(), Guid.NewGuid(), Normal.Variant, Normal.Mode, Normal.Type, Normal.BotLevel, expiresAt);
            items.Add(factory.CreateItem(lobby));
        }

        await fixture.PutCacheItemsAsync(items, token);

        // Act
        var query = new DistLobbyCommand(Until: expiresAt);
        var firstPage = await fixture.CommandAsync(LobbyCommands.Lobbies, query, null, token);
        var found = firstPage.Lobbies!.Select(lobby => lobby.Id).ToList();
        var cursor = firstPage.Cursor;
        while (cursor != null)
        {
            var next = query with { Cursor = cursor };
            var page = await fixture.CommandAsync(LobbyCommands.Lobbies, next, null, token);
            found.AddRange(page.Lobbies!.Select(lobby => lobby.Id));
            cursor = page.Cursor;
        }

        // Assert
        Assert.Equal(32, firstPage.Lobbies!.Length);
        Assert.Equal(expected.Order(), found.Order());
    }

    [Fact]
    public async Task PendingResultDiscoveryPagesAcrossAllShards()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var expected = Enumerable.Range(0, 40).Select(ShardedId).ToArray();
        var items = new List<Dictionary<string, AttributeValue>>();
        for (var index = 0; index < expected.Length; index++)
        {
            var result = new TerminalSessionResult(expected[index], Guid.NewGuid(), 1, 1, false);
            items.Add(new()
            {
                ["PK"] = new($"SESSION_RESULTS#{index % 16:D2}"),
                ["SK"] = new(expected[index].ToString("N")),
                ["Publication"] = new(JsonSerializer.Serialize(result, JsonSerializerOptions.Web))
            });
        }

        await fixture.PutCacheItemsAsync(items, token);

        // Act
        var firstPage = await repository.ListPublicationsAsync(Guid.Empty, token);
        var found = firstPage.Publications!.Select(publication => publication.Id).ToList();
        var next = firstPage.Next;
        while (next is { } cursor)
        {
            var page = await repository.ListPublicationsAsync(cursor, token);
            found.AddRange(page.Publications!.Select(publication => publication.Id));
            next = page.Next;
        }

        // Assert
        Assert.Equal(32, firstPage.Publications!.Length);
        Assert.Equal(expected.Order(), found.Order());
    }

    private static DistTurnDeadlineWorker DeadlineWorker(ServiceProvider services)
    {
        return services.GetServices<IHostedService>().OfType<DistTurnDeadlineWorker>().Single();
    }

    private static Guid ShardedId(int index)
    {
        // The first four bytes (little-endian) of a Guid select its shard, so index n lands in shard n % 16.
        var random = Guid.NewGuid().ToByteArray();
        return new Guid(index, 0, 0, random[8..]);
    }

    private static async Task<(Guid MatchId, Guid Player, Guid Opponent)> StartTimedGameAsync(
        DistMatchmakingStub fixture, ServiceProvider services, CancellationToken token)
    {
        var repository = Repository(services);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        await using var lease = await repository.AcquireStateAsync(id, token);
        var match = lease.Get()!;
        match.Player1.AcceptNextGame();
        match.Player2.AcceptNextGame();
        match.StartMatch(player);
        await lease.CommitAsync();
        return (id, player, opponent);
    }

    private sealed class DeadlineDeliveryStub(Guid? playerId = null, Guid generation = default,
        TaskCompletionSource<EventTurnTimerPayload>? warning = null, bool interrupt = false) : IDeadlineEventDelivery
    {
        private const string Connection = "current-socket";
        private int _warningLookups;

        internal int WarningLookups => Volatile.Read(ref _warningLookups);

        public (string ConnectionId, Guid ConnectionGeneration)? FindDeadlineRecipient(Guid player)
        {
            Interlocked.Increment(ref _warningLookups);
            return player == playerId ? (Connection, generation) : null;
        }

        public Task SendToClientAsync<T>(string connectionId, string name, EventResponseContract<T> response,
            CancellationToken token) where T : EventPayloadBase
        {
            if (connectionId == Connection && name == ServerEventTypes.TurnTimerEvent && response.Payload is EventTurnTimerPayload payload)
            {
                warning?.TrySetResult(payload);
                return interrupt ? Task.Delay(Timeout.InfiniteTimeSpan, token) : Task.CompletedTask;
            }

            return Task.CompletedTask;
        }

        public Task SendToGroupAsync<T>(string group, string name, EventResponseContract<T> response, CancellationToken token) where T : EventPayloadBase
        {
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string group, CancellationToken token)
        {
            return Task.CompletedTask;
        }
    }
}
