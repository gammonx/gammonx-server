using GammonX.Models.Contracts;

using GammonX.Server.Contracts;

using Serilog;

namespace GammonX.Server.Services;

// <inheritdoc />
internal sealed class DistTurnDeadlineWorker(
    [FromKeyedServices(typeof(SessionCommands))] IDistCacheClient client,
    MatchLifecycleService lifecycle,
    IDeadlineEventDelivery events,
    WorkerActivityGate activity,
    TimeProvider clock) : BackgroundService
{

    // <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        do
        {
            await activity.WaitUntilActiveAsync(stoppingToken);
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
        DateTimeOffset? cutoff = null;
        string? cursor = null;
        do
        {
            var command = new DistSessionCommand(DueThrough: cutoff, Cursor: cursor);
            var page = await SendAsync(SessionCommands.DueDeadlines, command, token);
            cutoff = page.AsOf ?? throw new InvalidDataException("Missing repository cutoff for due turn deadlines.");
            var deadlines = page.Deadlines ?? throw new InvalidDataException("Missing page of due turn deadlines.");
            if (deadlines.Length > 0)
            {
                // Due work keeps the workers running until it is drained, even without player activity on this server.
                activity.Signal();
            }

            foreach (var deadline in deadlines)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (deadline.ExpiresAt <= cutoff.Value)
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
        var started = clock.GetTimestamp();
        var result = await SendAsync(SessionCommands.ClaimWarning, command, token);
        if (result.Outcome != CacheOperationOutcome.Ok || result.WarningClaimUntil is not { } until || result.AsOf is not { } asOf ||
            events.FindDeadlineRecipient(deadline.PlayerId) != recipient)
        {
            return;
        }

        var remaining = until - asOf - clock.GetElapsedTime(started);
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

    private async Task ProcessExpiryAsync(SessionTurnDeadline deadline, CancellationToken token)
    {
        var fence = new SessionDeadlineFence(deadline.PlayerId, deadline.Generation, Guid.NewGuid());
        var command = new DistSessionCommand(deadline.MatchId, Deadline: fence);
        const int attempts = 3;
        var claimed = false;
        var resolved = false;
        try
        {
            for (var attempt = 0; attempt < attempts && !resolved; attempt++)
            {
                // Revalidate the claim and peer presence before loading history again after a revision conflict.
                var claim = await SendAsync(SessionCommands.ClaimExpiry, command, token);
                claimed = claim.Outcome == CacheOperationOutcome.Ok;
                if (!claimed)
                {
                    return;
                }

                if (deadline.Action == TurnDeadlineAction.Reconnect)
                {
                    var registrations = claim.Deadlines ?? throw new InvalidDataException("Missing claimed reconnect registrations.");
                    var everyoneAbsent = registrations.Any(item => item.PlayerId != deadline.PlayerId && item.Action == TurnDeadlineAction.Reconnect);
                    resolved = await lifecycle.TryResolveDistributedAbsenceAsync(deadline, fence, everyoneAbsent, token);
                }
                else
                {
                    resolved = await lifecycle.TryHandleDistributedTurnTimeoutAsync(deadline, fence, token);
                }
            }
        }
        finally
        {
            // Without a release, lost races or a failed call would hide the expiry until the claim's takeover time.
            var unresolvedClaim = claimed && !resolved;
            if (unresolvedClaim && !token.IsCancellationRequested)
            {
                await ReleaseExpiryAsync(command, token);
            }
        }
    }

    private async Task ReleaseExpiryAsync(DistSessionCommand command, CancellationToken token)
    {
        try
        {
            await SendAsync(SessionCommands.ReleaseExpiry, command, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            // Keep the original failure. Another worker takes over once the claim expires.
            Log.Warning(ex, "Unable to release the expiry claim for match {MatchId}, player {PlayerId}.",
                command.Id, command.Deadline!.PlayerId);
        }
    }

    private Task<DistSessionResult> SendAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        return client.SendAsync<DistSessionCommand, DistSessionResult>(operation, command, null, token);
    }
}
