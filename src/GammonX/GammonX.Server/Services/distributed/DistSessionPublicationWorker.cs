using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Extensions;
using GammonX.Server.Queue;

using Serilog;

namespace GammonX.Server.Services;

// <inheritdoc />
internal sealed class DistSessionPublicationWorker(
    DistMatchSessionRepository sessions,
    IWorkQueueService work,
    WorkerActivityGate activity)
    : BackgroundService
{
    // A result claim lapses after one minute, so this allows about ten minutes of retries before giving up.
    internal const int MaxAttempts = 10;

    // <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            await activity.WaitUntilActiveAsync(stoppingToken);
            try
            {
                await PublishPendingAsync(stoppingToken);
                // While the workers are parked, the session count metric keeps its last refreshed value.
                await sessions.RefreshCountAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Log.Warning(ex, "Unable to read distributed match results or refresh the session count.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task PublishPendingAsync(CancellationToken token)
    {
        Guid? cursor = Guid.Empty;
        while (cursor.HasValue)
        {
            var page = await sessions.ListPublicationsAsync(cursor.Value, token);
            if (page.Publications!.Length > 0)
            {
                // Pending results keep the workers running until they are published or dropped.
                activity.Signal();
            }

            foreach (var publication in page.Publications)
            {
                try
                {
                    await PublishAsync(publication, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Log.Warning(ex, "Unable to claim or acknowledge match {MatchId} result {PublicationId}.", publication.MatchId, publication.Id);
                }
            }

            cursor = page.Next;
        }
    }

    private async Task PublishAsync(TerminalSessionResult publication, CancellationToken token)
    {
        // Another game server holds the claim, or this result was already acknowledged.
        if (await sessions.ClaimPublicationAsync(publication.Id, token) is not { } attempt)
        {
            return;
        }

        try
        {
            await SendRecordsAsync(publication, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            var exhausted = attempt >= MaxAttempts;
            if (!exhausted)
            {
                // The claim lapses before the next attempt, which spaces out the retries.
                Log.Warning(ex, "Unable to publish match {MatchId} result {PublicationId} on attempt {Attempt} of {MaxAttempts}.",
                    publication.MatchId, publication.Id, attempt, MaxAttempts);
                return;
            }

            // There is no dead-letter queue. The log entry holds everything needed to replay the result from its revision.
            Log.Error(ex, "Dropping match {MatchId} result {PublicationId} after {Attempt} failed attempts. Revision {Revision}, " +
                "game round {GameRound}, match ended {MatchEnded}: its game, match, statistics or rating work may be incomplete.",
                publication.MatchId, publication.Id, attempt, publication.Revision, publication.GameRound, publication.MatchEnded);
        }

        await sessions.AcknowledgePublicationAsync(publication.Id, token);
    }

    private async Task SendRecordsAsync(TerminalSessionResult publication, CancellationToken token)
    {
        var match = await sessions.LoadPublicationAsync(publication, token);
        // Historical writers use the original game and match IDs. A retried or lapsed attempt can replay the same records.
        if (publication.GameRound != 0)
        {
            await work.EnqueueGameResultAsync(match.ToRecords(publication.GameRound), token);
        }

        if (publication.MatchEnded)
        {
            var records = match.ToRecords();
            await work.EnqueueMatchResultAsync(records, token);
            await work.EnqueueStatProcessingAsync(records, token);
            if (match.Modus == MatchModus.Ranked)
            {
                await work.EnqueueRatingProcessingAsync(records, token);
            }
        }
    }
}
