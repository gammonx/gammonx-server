using GammonX.Models.Contracts;

using GammonX.Server.Models;

namespace GammonX.Server.Services;

// <inheritdoc />
internal sealed class DistTurnDeadlineRegistration(
    [FromKeyedServices(typeof(SessionCommands))] IDistCacheClient client,
    ICancellationTokenService timers,
    DistMatchSessionRepository sessions)
    : ITurnDeadlineRegistration
{
    // <inheritdoc />
    public async ValueTask<TurnDeadline?> RegisterAsync(CancellationTokenKey key, TurnObligation obligation, string connectionId,
        DateTimeOffset warnAt, DateTimeOffset expiresAt)
    {
        var registration = await ReadPlayerDeadlineAsync(key, CancellationToken.None);
        if (registration == null || registration.Action != obligation.Action || registration.GameId != obligation.GameId ||
            registration.TurnNumber != obligation.TurnNumber)
        {
            return null;
        }

        var token = new CancellationTokenSource();
        timers.Store(key, token);
        return new TurnDeadline(key, token, obligation, connectionId, registration.WarnAt, registration.ExpiresAt, registration.Generation);
    }

    // <inheritdoc />
    public async ValueTask<bool> IsActiveAsync(TurnDeadline deadline, bool forWarning, CancellationToken cancellationToken)
    {
        if (deadline.Token.IsCancellationRequested || !timers.TryGet(deadline.Key, out var current) || !ReferenceEquals(current, deadline.Token))
        {
            return false;
        }

        var registration = await ReadPlayerDeadlineAsync(deadline.Key, cancellationToken);
        return registration != null && registration.Generation == deadline.Generation && (!forWarning || !registration.WarningSent);
    }

    // <inheritdoc />
    public async ValueTask RecordWarningAsync(TurnDeadline deadline, CancellationToken cancellationToken)
    {
        var fence = new SessionDeadlineFence(deadline.Key.PlayerId, deadline.Generation!.Value);
        var command = new DistSessionCommand(deadline.Key.MatchId, Deadline: fence);
        await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.RecordWarning, command, null, cancellationToken);
    }

    // <inheritdoc />
    public async Task<bool> UpdatePresenceAsync(Guid matchId, Guid playerId, Guid generation, bool connected, CancellationToken cancellationToken)
    {
        var presence = new SessionPresenceChange(playerId, generation, connected);
        var command = new DistSessionCommand(matchId, RequestId: Guid.NewGuid(), Presence: presence);
        var result = await sessions.MutateAsync(SessionCommands.UpdatePresence, command, cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }

    private async Task<SessionTurnDeadline?> ReadPlayerDeadlineAsync(CancellationTokenKey key, CancellationToken token)
    {
        var command = new DistSessionCommand(key.MatchId);
        var result = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.ReadDeadlines, command, null, token);
        return result.Deadlines?.SingleOrDefault(deadline => deadline.PlayerId == key.PlayerId);
    }
}
