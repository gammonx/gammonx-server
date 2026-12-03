using GammonX.Models.Enums;

using GammonX.Server.Extensions;
using GammonX.Server.Queue;

using Serilog;

namespace GammonX.Server.Services;

internal sealed class DistSessionPublicationWorker(DistMatchSessionRepository sessions, IWorkQueueService work) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                await PublishPendingAsync(stoppingToken);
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
            foreach (var publication in page.Publications!)
            {
                try
                {
                    var match = await sessions.LoadPublicationAsync(publication, token);
                    // Historical writers use the original game and match IDs. An interrupted pass can replay the same records.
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

                    await sessions.AcknowledgePublicationAsync(publication.Id, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Log.Warning(ex, "Unable to publish match {MatchId} result {PublicationId}.", publication.MatchId, publication.Id);
                }
            }

            cursor = page.Next;
        }
    }
}
