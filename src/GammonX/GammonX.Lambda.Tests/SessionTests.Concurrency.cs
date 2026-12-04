using System.Collections.Concurrent;
using System.Text.Json;

using GammonX.Server;

using Microsoft.AspNetCore.SignalR.Client;

using Xunit;

namespace GammonX.Lambda.Tests;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothPlayersCanJoinAndStartConcurrently(bool separateServers)
    {
        // Arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var player = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var id = await CreateLobbyAsync(fixture, Normal, player, opponent, token);
        var matchId = id.ToString("D");
        using var firstServer = await fixture.StartGameServerAsync(token);
        using var secondServer = separateServers ? await fixture.StartGameServerAsync(token) : null;
        await using var first = fixture.BuildHubConnection(firstServer, player, id);
        await using var second = fixture.BuildHubConnection(secondServer ?? firstServer, opponent, id);
        var errors = new ConcurrentQueue<string>();
        using var firstErrors = first.On<JsonElement>(ServerEventTypes.ErrorEvent, error => errors.Enqueue(error.GetRawText()));
        using var secondErrors = second.On<JsonElement>(ServerEventTypes.ErrorEvent, error => errors.Enqueue(error.GetRawText()));
        await first.StartAsync(token);
        await second.StartAsync(token);

        // Act
        var firstJoin = first.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, player.ToString("D"), token);
        var secondJoin = second.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, opponent.ToString("D"), token);
        await Task.WhenAll(firstJoin, secondJoin);
        var joined = await repository.GetAsync(id);
        var firstStart = first.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
        var secondStart = second.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
        await Task.WhenAll(firstStart, secondStart);

        // Equal opening rolls need a re-roll. After a tie, the first re-roll starts the match against the
        // other player's earlier roll, so re-roll one player at a time like the other hub flows.
        for (var round = 0; round < 15 && (await repository.GetAsync(id))?.StartedAt == null; round++)
        {
            await first.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            if ((await repository.GetAsync(id))?.StartedAt == null)
            {
                await second.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            }
        }

        // Assert
        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors));
        Assert.NotNull(joined);
        Assert.Equal(new[] { player, opponent }.Order(), new[] { joined.Player1.Id, joined.Player2.Id }.Order());
        var started = await repository.GetAsync(id);
        Assert.NotNull(started?.StartedAt);
    }
}
