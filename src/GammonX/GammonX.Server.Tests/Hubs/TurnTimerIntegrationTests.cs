using GammonX.Server.Contracts;
using GammonX.Server.Services;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Server.Tests.Hubs;

[Collection(MatchServerCollection.Name)]
public class TurnTimerIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public TurnTimerIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LocalJoinTimerWarnsAndRetiresTheLobbyAtTheOriginalDeadline()
    {
        // Arrange
        // DISTRIBUTED persists the join deadline and DistTurnDeadlineWorker fires it, so no local timer exists;
        // GammonX.Integration.Tests/Distributed covers the durable deadlines. Decide before the host with the
        // manually advanced clock starts, because the distributed workers cannot run on that clock.
        var cacheType = _factory.Services.GetRequiredService<IConfiguration>()["GAME_SERVICE:CACHE_TYPE"];
        var distributed = string.Equals(cacheType, "DISTRIBUTED", StringComparison.OrdinalIgnoreCase);
        Assert.SkipWhen(distributed, "Covers the local join timer, which DISTRIBUTED replaces with durable deadlines.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var clock = new DeadlineTestClock();
        await using var server = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock)));
        var setup = await TestHelper.SetupIntegrationTest(server);
        await using var first = setup.Player1Connection;
        await using var second = setup.Player2Connection;
        var warning = new TaskCompletionSource<EventTurnTimerPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var warningSubscription = first.On<EventResponseContract<EventTurnTimerPayload>>(ServerEventTypes.TurnTimerEvent,
            response => warning.TrySetResult(response.Payload));
        using var retirementSubscription = first.On<object>(ServerEventTypes.ForceDisconnectEvent, _ => retired.TrySetResult());
        var matchId = setup.MatchId!.Value;
        var timerKey = MatchLifecycleService.ConstructTokenKey(setup.Player1.PlayerId, matchId, CancellationTokenCategory.Turn);
        var timers = server.Services.GetRequiredService<ICancellationTokenService>();
        var matchmaking = server.Services.GetRequiredService<IMatchmakingService>();
        var registeredAt = clock.GetUtcNow();
        await first.StartAsync(token);
        while (!timers.TryGet(timerKey, out _))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), token);
        }

        // Act
        clock.SetUtcNow(registeredAt.AddSeconds(30));
        clock.FireDueTimers();
        var payload = await warning.Task.WaitAsync(token);
        clock.SetUtcNow(registeredAt.AddSeconds(60));
        clock.FireDueTimers();
        await retired.Task.WaitAsync(token);

        // Assert
        Assert.Equal(setup.Player1.PlayerId, payload.ActivePlayer);
        Assert.Equal(registeredAt.UtcDateTime.AddSeconds(60), payload.TurnExpiration);
        Assert.Null(payload.EventId);
        Assert.Null(await matchmaking.FindLobbyAsync(matchId, token));
    }
}
