using System.Collections.Concurrent;
using System.Text.Json;

using GammonX.Engine.Services;

using GammonX.Server;
using GammonX.Server.Services;

using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

using Moq;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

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
        var joined = await repository.GetAsync(id, token);
        for (var round = 0; round < 16 && (await repository.GetAsync(id, token))?.StartedAt == null; round++)
        {
            var firstStart = first.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            var secondStart = second.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            await Task.WhenAll(firstStart, secondStart);
        }

        // Assert
        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors));
        Assert.NotNull(joined);
        Assert.Equal(new[] { player, opponent }.Order(), new[] { joined.Player1.Id, joined.Player2.Id }.Order());
        var started = await repository.GetAsync(id, token);
        Assert.NotNull(started?.StartedAt);
    }

    [Fact]
    public async Task ConcurrentRerollsAfterTieUseBothFreshDice()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        var dice = new Mock<IDiceService>();
        dice.SetupSequence(service => service.Roll(1, 6)).Returns([4]).Returns([4]).Returns([2]).Returns([6]);
        var factory = Mock.Of<IDiceServiceFactory>(value => value.Create(DiceServiceType.Crypto) == dice.Object);
        var recipient = new Mock<ISingleClientProxy>();
        var hubContext = new Mock<IHubContext<MatchLobbyHub>>();
        hubContext.Setup(value => value.Clients.Client(It.IsAny<string>())).Returns(recipient.Object);
        var deliveryConnections = new LocalPlayerConnectionRepository();
        var events = new MatchEventDelivery(hubContext.Object, deliveryConnections);
        using var services = Clients(fixture, events, factory);
        var repository = Repository(services);
        var (id, player, opponent) = await SaveJoinedMatchAsync(fixture, repository, Normal, token);
        var connections = services.GetRequiredService<IPlayerConnectionRepository>();
        connections.GetOrCreate(player).SetConnectionId("one");
        connections.GetOrCreate(opponent).SetConnectionId("two");
        var first = Hub("one");
        var second = Hub("two");
        var matchId = id.ToString("D");
        await first.StartMatchAsync(matchId);
        await second.StartMatchAsync(matchId);
        var tied = await repository.GetAsync(id, token);
        Assert.NotNull(tied);
        Assert.Null(tied.Player1.StartDiceRoll);
        Assert.Null(tied.Player2.StartDiceRoll);
        Assert.Null(tied.StartedAt);

        // Act
        Task firstReroll;
        Task secondReroll;
        await using (var held = await repository.AcquireStateAsync(id, token))
        {
            firstReroll = first.StartMatchAsync(matchId);
            secondReroll = second.StartMatchAsync(matchId);
            Assert.False(firstReroll.IsCompleted);
            Assert.False(secondReroll.IsCompleted);
        }
        await Task.WhenAll(firstReroll, secondReroll);

        // Assert
        var started = await repository.GetAsync(id, token);
        Assert.NotNull(started?.StartedAt);
        var opening = new[] { started.Player1.StartDiceRoll, started.Player2.StartDiceRoll };
        Assert.Equal(new int?[] { 2, 6 }, opening.Order());
        var game = started.GetGameSession(1);
        Assert.NotNull(game);
        var winner = started.Player1.StartDiceRoll == 6 ? player : opponent;
        Assert.Equal(winner, game.ActivePlayer);
        Assert.Equal(new[] { 2, 6 }, game.DiceRolls.Select(die => die.Roll).Order());
        recipient.Verify(client => client.SendCoreAsync(ServerEventTypes.ErrorEvent, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Never);
        dice.Verify(service => service.Roll(1, 6), Times.Exactly(4));

        MatchLobbyHub Hub(string connectionId)
        {
            var context = Mock.Of<HubCallerContext>(value => value.ConnectionId == connectionId && value.ConnectionAborted == token);
            var clients = Mock.Of<IHubCallerClients>(value => value.Caller == recipient.Object);
            return new MatchLobbyHub(services) { Context = context, Clients = clients };
        }
    }
}
