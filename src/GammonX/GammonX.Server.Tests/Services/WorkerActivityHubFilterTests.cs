using GammonX.Server.Services;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

using Moq;

namespace GammonX.Server.Tests.Services;

public sealed class WorkerActivityHubFilterTests
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    private readonly ManualClock _clock = new();

    private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();

    private readonly HubCallerContext _caller = Mock.Of<HubCallerContext>();

    private readonly Hub _hub = new Mock<Hub>().Object;

    [Fact]
    public async Task HubMethodCallWakesTheWorkers()
    {
        // Arrange
        var (gate, filter) = CreateIdleFilter();
        var method = typeof(object).GetMethod(nameof(ToString))!;
        var context = new HubInvocationContext(_caller, _services, _hub, method, []);
        var invoked = false;

        // Act
        await filter.InvokeMethodAsync(context, _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>(null);
        });

        // Assert
        Assert.True(invoked);
        Assert.True(gate.IsActive);
    }

    [Fact]
    public async Task ConnectWakesTheWorkers()
    {
        // Arrange
        var (gate, filter) = CreateIdleFilter();
        var context = new HubLifetimeContext(_caller, _services, _hub);
        var invoked = false;

        // Act
        await filter.OnConnectedAsync(context, _ =>
        {
            invoked = true;
            return Task.CompletedTask;
        });

        // Assert
        Assert.True(invoked);
        Assert.True(gate.IsActive);
    }

    [Fact]
    public async Task DisconnectWakesTheWorkers()
    {
        // Arrange
        var (gate, filter) = CreateIdleFilter();
        var context = new HubLifetimeContext(_caller, _services, _hub);
        var invoked = false;

        // Act
        await filter.OnDisconnectedAsync(context, null, (_, _) =>
        {
            invoked = true;
            return Task.CompletedTask;
        });

        // Assert
        Assert.True(invoked);
        Assert.True(gate.IsActive);
    }

    private (WorkerActivityGate Gate, WorkerActivityHubFilter Filter) CreateIdleFilter()
    {
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout);
        Assert.False(gate.IsActive);

        var filter = new WorkerActivityHubFilter(gate);
        return (gate, filter);
    }
}
