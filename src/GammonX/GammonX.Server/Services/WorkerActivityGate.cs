using Serilog;

namespace GammonX.Server.Services;

/// <summary>
/// Parks the polling background workers while the game service sees no usage, so an idle server sends no cache requests.
/// </summary>
/// <remarks>
/// Usage (hub calls, API requests and pending work found by the workers) is reported through <see cref="Signal"/>.
/// The gate stays open for <see cref="IdleTimeout"/> after the last signal and opens again on the next signal.
/// Creating the gate counts as activity, so work left in the cache by a previous process is handled after a restart.
/// </remarks>
internal sealed class WorkerActivityGate
{
    private readonly TimeProvider _clock;

    private readonly Lock _sync = new();

    private long _lastActivityTicks;

    private bool _paused;

    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Gets the time without activity after which the workers are parked, or <c>null</c> if the gate never closes.
    /// </summary>
    public TimeSpan? IdleTimeout { get; }

    /// <summary>
    /// Gets a value indicating whether the workers may run a pass.
    /// </summary>
    public bool IsActive
    {
        get
        {
            if (IdleTimeout is not { } timeout)
            {
                return true;
            }

            var idle = _clock.GetUtcNow().UtcTicks - Interlocked.Read(ref _lastActivityTicks);
            return idle < timeout.Ticks;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkerActivityGate"/> class.
    /// </summary>
    /// <param name="clock">The clock providing the UTC time of the activity.</param>
    /// <param name="idleTimeout">
    /// The time without activity after which the workers are parked, or <c>null</c> to keep the gate always open.
    /// </param>
    public WorkerActivityGate(TimeProvider clock, TimeSpan? idleTimeout)
    {
        _clock = clock;
        IdleTimeout = idleTimeout;
        _lastActivityTicks = clock.GetUtcNow().UtcTicks;
    }

    /// <summary>
    /// Records usage of the game service and wakes parked workers.
    /// </summary>
    public void Signal()
    {
        if (IdleTimeout == null)
        {
            return;
        }

        // The timestamp is written before the lock, so a worker that parks concurrently either sees it or is woken below.
        Interlocked.Exchange(ref _lastActivityTicks, _clock.GetUtcNow().UtcTicks);

        TaskCompletionSource? wake = null;
        lock (_sync)
        {
            if (_paused)
            {
                _paused = false;
                wake = _wake;
                _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        if (wake != null)
        {
            Log.Information("Background workers resumed after game service activity.");
            wake.TrySetResult();
        }
    }

    /// <summary>
    /// Waits until the gate is open.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait when the worker stops.</param>
    /// <returns>A task that completes immediately while the gate is open, otherwise on the next <see cref="Signal"/>.</returns>
    /// <exception cref="OperationCanceledException">Thrown if <paramref name="cancellationToken"/> is canceled while parked.</exception>
    public Task WaitUntilActiveAsync(CancellationToken cancellationToken)
    {
        if (IsActive)
        {
            return Task.CompletedTask;
        }

        lock (_sync)
        {
            if (IsActive)
            {
                return Task.CompletedTask;
            }

            if (!_paused)
            {
                _paused = true;
                Log.Information("Background workers paused after {IdleTimeout} without game service activity.", IdleTimeout);
            }

            return _wake.Task.WaitAsync(cancellationToken);
        }
    }
}
