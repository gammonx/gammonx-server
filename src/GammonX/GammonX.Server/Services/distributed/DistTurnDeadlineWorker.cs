using GammonX.Models.Contracts;

using GammonX.Server.Contracts;

using Serilog;

namespace GammonX.Server.Services;

internal sealed class DistTurnDeadlineWorker(
    [FromKeyedServices(typeof(SessionCommands))] IDistCacheClient client,
    MatchLifecycleService lifecycle,
    IDeadlineEventDelivery events,
    TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        do
        {
            try
            {
                await ProcessDueAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Log.Warning(ex, "Unable to discover due turn deadlines.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task ProcessDueAsync(CancellationToken token)
    {
        var cutoff = clock.GetUtcNow();
        string? cursor = null;
        do
        {
            var command = new DistSessionCommand(DueThrough: cutoff, Cursor: cursor);
            var page = await SendAsync(SessionCommands.DueDeadlines, command, token);
            foreach (var deadline in page.Deadlines ?? throw new InvalidDataException("Missing page of due turn deadlines."))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (deadline.ExpiresAt <= clock.GetUtcNow())
                    {
                        await ProcessExpiryAsync(deadline, token);
                    }
                    else if (!deadline.WarningSent)
                    {
                        await ProcessWarningAsync(deadline, token);
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Log.Warning(ex, "Unable to process turn deadline {Generation} for match {MatchId}, player {PlayerId}.",
                        deadline.Generation, deadline.MatchId, deadline.PlayerId);
                }
            }

            cursor = page.Cursor;
        }
        while (cursor != null);
    }

    private async Task ProcessWarningAsync(SessionTurnDeadline deadline, CancellationToken token)
    {
        if (events.FindDeadlineRecipient(deadline.PlayerId) is not { } recipient)
        {
            return;
        }

        var fence = new SessionDeadlineFence(deadline.PlayerId, deadline.Generation);
        var claim = new SessionWarningClaim(Guid.NewGuid(), recipient.ConnectionGeneration);
        var command = new DistSessionCommand(deadline.MatchId, Deadline: fence, WarningClaim: claim);
        var result = await SendAsync(SessionCommands.ClaimWarning, command, token);
        if (result.Outcome != CacheOperationOutcome.Ok || result.WarningClaimUntil is not { } until ||
            events.FindDeadlineRecipient(deadline.PlayerId) != recipient)
        {
            return;
        }

        var remaining = until - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            return;
        }

        using var budget = new CancellationTokenSource(remaining, clock);
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(token, budget.Token);
        var payload = new EventTurnTimerPayload
        {
            ActivePlayer = deadline.PlayerId,
            TurnExpiration = deadline.ExpiresAt.UtcDateTime,
            EventId = deadline.Generation
        };
        var response = new EventResponseContract<EventTurnTimerPayload>(ServerEventTypes.TurnTimerEvent, payload);
        await events.SendToClientAsync(recipient.ConnectionId, ServerEventTypes.TurnTimerEvent, response, delivery.Token);
        await SendAsync(SessionCommands.RecordWarning, command, token);
    }

    private async Task ProcessAbsenceAsync(SessionTurnDeadline deadline, CancellationToken token)
    {
        const int attempts = 3;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            // Re-read on every attempt: a reconnect replaces the registration, and the other player's absence decides the outcome.
            var command = new DistSessionCommand(deadline.MatchId);
            var current = (await SendAsync(SessionCommands.ReadDeadlines, command, token)).Deadlines ?? [];
            var stillDue = current.Any(item => item.PlayerId == deadline.PlayerId && item.Generation == deadline.Generation);
            if (!stillDue)
            {
                return;
            }

            var otherAbsences = current
                .Where(item => item.PlayerId != deadline.PlayerId && item.Action == TurnDeadlineAction.Reconnect)
                .ToArray();
            // While the opponent is also away but still inside their grace period, wait for them; the registration stays due.
            var waitForOpponent = otherAbsences.Any(item => item.ExpiresAt > clock.GetUtcNow());
            if (waitForOpponent)
            {
                return;
            }

            var everyoneAbsent = otherAbsences.Length > 0;
            if (await lifecycle.TryResolveDistributedAbsenceAsync(deadline, everyoneAbsent, token))
            {
                return;
            }
        }
    }

    private async Task ProcessExpiryAsync(SessionTurnDeadline deadline, CancellationToken token)
    {
        if (deadline.Action == TurnDeadlineAction.Reconnect)
        {
            await ProcessAbsenceAsync(deadline, token);
            return;
        }

        const int attempts = 3;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (await lifecycle.TryHandleDistributedTurnTimeoutAsync(deadline, token))
            {
                return;
            }

            // The revision can change while the same action is still owed. Recheck the generation before reading another lease.
            var command = new DistSessionCommand(deadline.MatchId);
            var current = await SendAsync(SessionCommands.ReadDeadlines, command, token);
            if (current.Deadlines?.Any(item => item.PlayerId == deadline.PlayerId && item.Generation == deadline.Generation) != true)
            {
                return;
            }
        }
    }

    private Task<DistSessionResult> SendAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        return client.SendAsync<DistSessionCommand, DistSessionResult>(operation, command, null, token);
    }
}
