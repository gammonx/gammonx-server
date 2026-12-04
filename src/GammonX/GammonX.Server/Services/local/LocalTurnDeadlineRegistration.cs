using GammonX.Server.Models;

namespace GammonX.Server.Services;

// <inheritdoc />
internal sealed class LocalTurnDeadlineRegistration(ICancellationTokenService timers) : ITurnDeadlineRegistration
{
    // <inheritdoc />
    public ValueTask<TurnDeadline?> RegisterAsync(
        CancellationTokenKey key,
        TurnObligation obligation,
        string connectionId,
        DateTimeOffset warnAt,
        DateTimeOffset expiresAt)
    {
        var token = new CancellationTokenSource();
        timers.Store(key, token);
        var deadline = new TurnDeadline(key, token, obligation, connectionId, warnAt, expiresAt);
        return ValueTask.FromResult<TurnDeadline?>(deadline);
    }

    // <inheritdoc />
    public Task<bool> UpdatePresenceAsync(Guid matchId, Guid playerId, Guid generation, bool connected, TimeSpan? gracePeriod, CancellationToken cancellationToken)
    {
        return Task.FromResult(true);
    }
}
