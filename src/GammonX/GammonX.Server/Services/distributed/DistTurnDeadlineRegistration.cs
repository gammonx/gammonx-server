using GammonX.Models.Contracts;

using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <inheritdoc />
internal sealed class DistTurnDeadlineRegistration(DistMatchSessionRepository sessions) : ITurnDeadlineRegistration
{
    /// <inheritdoc />
    public ValueTask<TurnDeadline?> RegisterAsync(CancellationTokenKey key, TurnObligation obligation, string connectionId,
        DateTimeOffset warnAt, DateTimeOffset expiresAt)
    {
        // The session transaction registers the deadline, and the distributed worker schedules its delivery.
        return ValueTask.FromResult<TurnDeadline?>(null);
    }

    /// <inheritdoc />
    public async Task<bool> UpdatePresenceAsync(Guid matchId, Guid playerId, Guid generation, bool connected, CancellationToken cancellationToken)
    {
        var presence = new SessionPresenceChange(playerId, generation, connected);
        var command = new DistSessionCommand(matchId, RequestId: Guid.NewGuid(), Presence: presence);
        var result = await sessions.MutateAsync(SessionCommands.UpdatePresence, command, cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }
}
