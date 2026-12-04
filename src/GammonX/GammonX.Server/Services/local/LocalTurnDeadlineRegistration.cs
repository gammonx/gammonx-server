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
    public ValueTask<bool> IsActiveAsync(TurnDeadline deadline, bool forWarning, CancellationToken cancellationToken)
    {
        var current = timers.TryGet(deadline.Key, out var registered) && ReferenceEquals(registered, deadline.Token);
        return ValueTask.FromResult(current && !deadline.Token.IsCancellationRequested);
    }

    // <inheritdoc />
    public ValueTask RecordWarningAsync(TurnDeadline deadline, CancellationToken cancellationToken)
    {
        return ValueTask.CompletedTask;
    }

    // <inheritdoc />
    public Task<bool> UpdatePresenceAsync(Guid matchId, Guid playerId, Guid generation, bool connected, CancellationToken cancellationToken)
    {
        return Task.FromResult(true);
    }
}