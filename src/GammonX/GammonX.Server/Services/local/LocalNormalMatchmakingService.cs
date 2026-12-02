using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Simple matchmaking service that allows players to join a queue and find matches.
    /// </summary>
    internal class LocalNormalMatchmakingService : LocalMatchmakingServiceBase
    {
        // <inheritdoc />
        public override MatchModus Modus => MatchModus.Normal;

        public LocalNormalMatchmakingService(IPlayerConnectionRepository playerConnectionRepository, LocalMatchParticipation? participation = null)
            : base(playerConnectionRepository, participation)
        {
            // pass
        }

        // <inheritdoc />
        public override Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
        {
            if (queueKey.MatchModus != MatchModus.Normal)
            {
                throw new InvalidOperationException("match modus must be of type normal in order to join this queue");
            }

            // A clients bot difficulty preference must not split the normal queue.
            var ticket = new LobbyTicket(Guid.NewGuid(), playerId, queueKey with { BotLevel = BotLevel.Unknown }, DateTime.UtcNow, 0);

            return Task.FromResult(Participation.Join(ticket, () => Enqueue(ticket), () => _tickets.TryRemove(ticket.Id, out _)));
        }

        // <inheritdoc />
        public override Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
        {
            var ticketsByQueueKey = _modeQueues.Where(mq => mq.Key.MatchModus == Modus);

            foreach (var (queueKey, queue) in ticketsByQueueKey)
            {
                while (queue.TryDequeue(out var idA))
                {
                    // we deticket ids from the mode queue and do not readd them if no related ticket is found
                    if (!_tickets.TryGetValue(idA, out var firstTicket))
                        continue;

                    if (!queue.TryDequeue(out var idB))
                    {
                        // we requeue a and cancel the active search iteration if no other player is queued up
                        queue.Enqueue(idA);
                        break;
                    }

                    if (!_tickets.TryGetValue(idB, out var secondTicket))
                    {
                        // we reticket a if no ticket b is found
                        queue.Enqueue(idA);
                        continue;
                    }

                    MatchQueuedTickets(queueKey, firstTicket, secondTicket);
                }
            }

            return Task.CompletedTask;
        }
    }
}
