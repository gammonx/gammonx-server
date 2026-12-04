using GammonX.Server.Models;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Fact]
    public async Task ExhaustedSessionCountContentionIsRetriedInsteadOfReportedAsAConflict()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var player = new PlayerConnection(Guid.NewGuid(), "one");
        var id = await CreateLobbyAsync(fixture, Normal, player.Id, Guid.NewGuid(), token);
        var key = new QueueKey(Normal.Variant, Normal.Mode, Normal.Type);
        await using var lease = await repository.AcquireStateAsync(id, token);
        (await lease.GetOrCreateAsync(key)).JoinSession(player);
        // Use up Lambda's whole transaction retry budget with lost races on the session count.
        fixture.FailNextSessionCountTransactions(8);

        // Act
        var committed = await lease.TryCommitAsync();

        // Assert
        // Lambda reports the exhausted contention as retryable (503), and the cache client's retry commits.
        Assert.True(committed);
        Assert.Equal(0, fixture.PendingCountConflicts);
        await repository.RefreshCountAsync(token);
        Assert.Equal(1, repository.Count);
    }

    [Fact]
    public async Task SessionCountSumsItsShardsAcrossCreatedAndRemovedSessions()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var matches = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            var (id, _, _) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
            matches.Add(id);
        }

        // Act
        await repository.RefreshCountAsync(token);
        var afterCreation = repository.Count;
        await using (var lease = await repository.AcquireStateAsync(matches[0], token))
        {
            Assert.True(await lease.TryRemoveAsync());
        }

        await repository.RefreshCountAsync(token);

        // Assert
        Assert.Equal(3, afterCreation);
        Assert.Equal(2, repository.Count);
    }
}
