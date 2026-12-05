namespace GammonX.Server.Tests.Utils;

/// <summary>
/// Provides a UTC time that only changes when a test advances it.
/// </summary>
internal sealed class ManualClock : TimeProvider
{
    private long _nowTicks = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        var ticks = Interlocked.Read(ref _nowTicks);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <summary>
    /// Moves the clock forward.
    /// </summary>
    /// <param name="duration">The time to add to the current UTC time.</param>
    public void Advance(TimeSpan duration)
    {
        Interlocked.Add(ref _nowTicks, duration.Ticks);
    }
}
