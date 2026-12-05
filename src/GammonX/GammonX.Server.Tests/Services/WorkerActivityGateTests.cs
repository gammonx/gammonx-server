using GammonX.Server.Services;
using GammonX.Server.Tests.Utils;

namespace GammonX.Server.Tests.Services;

public sealed class WorkerActivityGateTests
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    private readonly ManualClock _clock = new();

    [Fact]
    public void IsActiveAfterCreation()
    {
        // Arrange
        var gate = new WorkerActivityGate(_clock, IdleTimeout);

        // Act
        var waiting = gate.WaitUntilActiveAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(gate.IsActive);
        Assert.True(waiting.IsCompletedSuccessfully);
    }

    [Fact]
    public void ParksWorkersOnceTheIdleTimeoutElapsed()
    {
        // Arrange
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout - TimeSpan.FromSeconds(1));
        var activeBeforeTimeout = gate.IsActive;

        // Act
        _clock.Advance(TimeSpan.FromSeconds(1));
        var waiting = gate.WaitUntilActiveAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(activeBeforeTimeout);
        Assert.False(gate.IsActive);
        Assert.False(waiting.IsCompleted);
    }

    [Fact]
    public void SignalExtendsTheIdleWindow()
    {
        // Arrange
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout - TimeSpan.FromSeconds(1));

        // Act
        gate.Signal();
        _clock.Advance(IdleTimeout - TimeSpan.FromSeconds(1));

        // Assert
        Assert.True(gate.IsActive);
    }

    [Fact]
    public async Task SignalWakesEveryParkedWorker()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout);
        var first = gate.WaitUntilActiveAsync(token);
        var second = gate.WaitUntilActiveAsync(token);

        // Act
        gate.Signal();

        // Assert
        await first.WaitAsync(TimeSpan.FromSeconds(5), token);
        await second.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(gate.IsActive);
    }

    [Fact]
    public async Task WorkersParkAgainAfterTheNextIdleTimeout()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout);
        var parked = gate.WaitUntilActiveAsync(token);
        gate.Signal();
        await parked.WaitAsync(TimeSpan.FromSeconds(5), token);

        // Act
        _clock.Advance(IdleTimeout);
        var parkedAgain = gate.WaitUntilActiveAsync(token);

        // Assert
        Assert.False(parkedAgain.IsCompleted);
        gate.Signal();
        await parkedAgain.WaitAsync(TimeSpan.FromSeconds(5), token);
    }

    [Fact]
    public async Task CancellationEndsAParkedWait()
    {
        // Arrange
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var gate = new WorkerActivityGate(_clock, IdleTimeout);
        _clock.Advance(IdleTimeout);
        var waiting = gate.WaitUntilActiveAsync(stopping.Token);

        // Act
        await stopping.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public void GateWithoutIdleTimeoutNeverParks()
    {
        // Arrange
        var gate = new WorkerActivityGate(_clock, idleTimeout: null);

        // Act
        _clock.Advance(TimeSpan.FromDays(365));
        var waiting = gate.WaitUntilActiveAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(gate.IsActive);
        Assert.True(waiting.IsCompletedSuccessfully);
    }
}
