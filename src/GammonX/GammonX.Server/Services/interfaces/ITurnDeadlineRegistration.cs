using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Registers a players current turn obligation before its warning and expiry are scheduled.
/// </summary>
internal interface ITurnDeadlineRegistration
{
    /// <summary>
    /// Registers a players current turn obligation before its warning and expiry are scheduled.
    /// </summary>
    /// <param name="key">The key for the turn deadline.</param>
    /// <param name="obligation">The turn obligation.</param>
    /// <param name="connectionId">The connection ID of the player.</param>
    /// <param name="warnAt">The time at which to warn the player.</param>
    /// <param name="expiresAt">The time at which the turn expires.</param>
    /// <returns>The registered turn deadline.</returns>
    ValueTask<TurnDeadline> RegisterAsync(
        CancellationTokenKey key,
        TurnObligation obligation,
        string connectionId,
        DateTimeOffset warnAt,
        DateTimeOffset expiresAt);
}

// <inheritdoc />
internal sealed class InMemoryTurnDeadlineRegistration(ICancellationTokenService timers) : ITurnDeadlineRegistration
{
    // <inheritdoc />
    public ValueTask<TurnDeadline> RegisterAsync(
        CancellationTokenKey key,
        TurnObligation obligation,
        string connectionId,
        DateTimeOffset warnAt,
        DateTimeOffset expiresAt)
    {
        var token = new CancellationTokenSource();
        timers.Store(key, token);
        return ValueTask.FromResult(new TurnDeadline(key, token, obligation, connectionId, warnAt, expiresAt));
    }
}
