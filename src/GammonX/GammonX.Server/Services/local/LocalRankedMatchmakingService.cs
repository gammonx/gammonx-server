using GammonX.Models.Enums;
using GammonX.Models.Contracts;

using GammonX.Server.Models;
using GammonX.Server.Repository;

namespace GammonX.Server.Services
{
    // <inheritdoc />
    internal class LocalRankedMatchmakingService : LocalMatchmakingServiceBase
    {
        private readonly IRepositoryClient _repoClient;

        private readonly SemaphoreSlim _matchingLock = new(1, 1);

        // <inheritdoc />
        public override MatchModus Modus => MatchModus.Ranked;

        /// <summary>
        /// Gets the time a ticket waits for a human opponent before it is paired with a bot.
        /// </summary>
        internal TimeSpan BotFallbackGrace { get; init; } = LobbyRules.RankedBotGrace;

        public LocalRankedMatchmakingService(IPlayerConnectionRepository playerConnectionRepository, IRepositoryClient client, LocalMatchParticipation? participation = null)
            : base(playerConnectionRepository, participation)
        {
            _repoClient = client;
        }

        // <inheritdoc />
        public override async Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
        {
            if (queueKey.MatchModus != MatchModus.Ranked)
            {
                throw new InvalidOperationException("Match modus must be of type ranked in order to join this queue");
            }

            queueKey = queueKey with { BotLevel = BotLevel.Unknown };
            if (Participation.FindTicket(playerId, queueKey) is { } existing)
            {
                return existing;
            }
            var ratingResponse = await _repoClient.GetRatingAsync(playerId, queueKey.MatchVariant, queueKey.MatchType, cancellationToken);
            // use default glicko2 rating if player has no rating yet
            var relevantRating = ratingResponse?.Rating ?? 1200;

            var ticket = new LobbyTicket(Guid.NewGuid(), playerId, queueKey, DateTime.UtcNow, relevantRating);

            return Participation.Join(ticket, () => Enqueue(ticket), () => Tickets.TryRemove(ticket.Id, out _));
        }

        // <inheritdoc />
        public override async Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
        {
            // Rating reads yield to other callers. Only one pass may claim opponents at a time.
            await _matchingLock.WaitAsync(cancellationToken);

            try
            {
                var ratingsByKey = new Dictionary<QueueKey, (BotLevel Level, double Rating)[]>();

                foreach (var (queueKey, queue) in ModeQueues.Where(mq => mq.Key.MatchModus == Modus))
                {
                    var count = queue.Count;

                    for (var i = 0; i < count && queue.TryDequeue(out var idA); i++)
                    {
                        if (!Tickets.TryGetValue(idA, out var firstTicket))
                        {
                            continue;
                        }

                        // We first try to match to a player
                        if (TryFindRankedPartner(queueKey, firstTicket, out var secondTicket))
                        {
                            MatchQueuedTickets(queueKey with { BotLevel = BotLevel.Unknown }, firstTicket, secondTicket);

                            continue;
                        }

                        // Keep the ticket queued for a short grace period so a human opponent can still join.
                        var botFallbackDue = DateTime.UtcNow - firstTicket.EnqueuedAtUtc >= BotFallbackGrace;
                        if (!botFallbackDue)
                        {
                            queue.Enqueue(firstTicket.Id);
                            continue;
                        }

                        var ratingKey = queueKey with { BotLevel = BotLevel.Unknown };

                        if (!ratingsByKey.TryGetValue(ratingKey, out var ratings))
                        {
                            try
                            {
                                ratings = await RankedBotRatings.GetBotRatingsAsync(_repoClient, ratingKey.MatchVariant, ratingKey.MatchType, cancellationToken);
                                ratingsByKey[ratingKey] = ratings;
                            }
                            catch
                            {
                                // Retry the dequeued player on the next pass if the rating service failed.
                                queue.Enqueue(firstTicket.Id);
                                throw;
                            }
                        }


                        var level = RankedBotRatings.SelectBotLevel(firstTicket.CurrentRating, ratings);

                        // We try to match the searching player with an equivalent bot player
                        MatchQueuedTickets(ratingKey with { BotLevel = level }, firstTicket);
                    }
                }
            }
            finally
            {
                _matchingLock.Release();
            }
        }

        private bool TryFindRankedPartner(QueueKey key, LobbyTicket firstTicket, out LobbyTicket secondTicket)
        {
            secondTicket = null!;

            if (!ModeQueues.TryGetValue(key, out var queue))
            {
                return false;
            }

            var count = queue.Count;
            for (var i = 0; i < count && queue.TryDequeue(out var ticketId); i++)
            {
                if (!Tickets.TryGetValue(ticketId, out var candidate))
                {
                    continue;
                }

                if (candidate.PlayerId != firstTicket.PlayerId && LobbyRules.Eligible(firstTicket.CurrentRating, firstTicket.EnqueuedAtUtc,
                    candidate.CurrentRating, candidate.EnqueuedAtUtc, DateTimeOffset.UtcNow))
                {
                    secondTicket = candidate;
                    return true;
                }

                queue.Enqueue(ticketId);
            }

            return false;
        }

    }
}
