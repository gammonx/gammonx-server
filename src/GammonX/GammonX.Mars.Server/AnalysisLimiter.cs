using Microsoft.Extensions.Options;

namespace GammonX.Mars.Server;

/// <summary>
/// Bounds the number of game analyses that run at the same time.
/// </summary>
/// <remarks>
/// Only the analysis endpoint takes a slot; the bot endpoints run unbounded so analyses cannot delay live bot moves
/// by queueing in front of them.
/// </remarks>
public sealed class AnalysisLimiter : IDisposable
{
    private readonly SemaphoreSlim _slots;

    /// <summary>
    /// Gets how long a request waits for a free slot.
    /// </summary>
    public TimeSpan QueueTimeout { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="AnalysisLimiter"/> class.
    /// </summary>
    /// <param name="options">The analysis settings.</param>
    public AnalysisLimiter(IOptions<AnalysisServiceOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var slotCount = Math.Max(1, options.Value.MAX_CONCURRENT_GAMES);
        _slots = new SemaphoreSlim(slotCount, slotCount);
        QueueTimeout = TimeSpan.FromSeconds(Math.Max(0, options.Value.QUEUE_TIMEOUT_SECONDS));
    }

    /// <summary>
    /// Waits up to <see cref="QueueTimeout"/> for a free analysis slot.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The slot, released on dispose, or <c>null</c> if no slot became free in time.</returns>
    public async Task<IDisposable?> TryEnterAsync(CancellationToken cancellationToken)
    {
        var entered = await _slots.WaitAsync(QueueTimeout, cancellationToken);
        return entered ? new Slot(_slots) : null;
    }

    // <inheritdoc />
    public void Dispose()
    {
        _slots.Dispose();
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            // a slot is released once, even if it is disposed twice
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
