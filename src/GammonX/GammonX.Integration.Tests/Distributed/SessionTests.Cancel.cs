using GammonX.Models.Contracts;

using GammonX.Server.Services;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelBeforeStartAbandonsTheDistributedLobbyAndReleasesBothPlayers(bool joinedSession)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture, new DeadlineDeliveryStub());
        var repository = Repository(services);
        Guid id, player, opponent;
        if (joinedSession)
        {
            // Both players connected and claimed their seats, but the match has not started.
            (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        }
        else
        {
            // Paired players who never connected: only the lobby exists.
            player = Guid.NewGuid();
            opponent = Guid.NewGuid();
            id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        }

        var cleanup = services.GetRequiredService<LobbyCleanupService>();
        var otherQueue = Normal with { Type = MatchType.CashGame };

        // Act
        var cancelled = await cleanup.TryCancelUnstartedAsync(id, token);

        // Assert
        Assert.True(cancelled);
        Assert.Null(await repository.GetAsync(id, token));
        var lobby = await fixture.CommandAsync(LobbyCommands.Lobby, new(id), null, token);
        Assert.Equal(CacheOperationOutcome.Missing, lobby.Outcome);
        foreach (var participant in new[] { player, opponent })
        {
            var join = new DistLobbyCommand(RequestId: Guid.NewGuid(), Queue: otherQueue);
            var rejoined = await fixture.CommandAsync(LobbyCommands.Join, join, participant, token);
            Assert.Equal(CacheOperationOutcome.Ok, rejoined.Outcome);
        }
    }
}
