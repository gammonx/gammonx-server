using System.Runtime.CompilerServices;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Models;
using GammonX.Server.Repository;

using Serilog;

namespace GammonX.Server.Services;

internal sealed class DistLobbyCount
{
    internal int Value;
}

/// <inheritdoc />
internal sealed class DistMatchmakingService(
    MatchModus mode,
    [FromKeyedServices(typeof(LobbyCommands))] IDistCacheClient client,
    IRepositoryClient ratings,
    TimeProvider clock,
    DistLobbyCount lobbyCount,
    WorkerActivityGate activity)
    : IMatchmakingService
{

    private DateTimeOffset _nextCount;

    /// <inheritdoc />
    public int LobbyCount => Volatile.Read(ref lobbyCount.Value);

    /// <inheritdoc />
    public async Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default)
    {
        if (mode != MatchModus.Unknown && mode != queueKey.MatchModus)
        {
            throw new InvalidOperationException("Queue mode does not match this matchmaking service.");
        }

        // Rejects the request before the cache call so both providers report the same validation error.
        var botLevelMissing = queueKey.BotLevel == BotLevel.Unknown || !Enum.IsDefined(queueKey.BotLevel);
        if (queueKey.MatchModus == MatchModus.Bot && botLevelMissing)
        {
            throw new InvalidOperationException("bot level must be specified in order to join this queue");
        }

        var queue = new DistLobbyQueue(
            queueKey.MatchVariant,
            queueKey.MatchModus,
            queueKey.MatchType,
            queueKey.MatchModus == MatchModus.Bot ? queueKey.BotLevel : BotLevel.Unknown);

        if (queue.Mode == MatchModus.Ranked)
        {
            var resumed = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Resume, new(RequestId: Guid.NewGuid(), Queue: queue), playerId, cancellationToken);
            if (resumed.Outcome != CacheOperationOutcome.Missing)
            {
                return JoinedTicket(resumed);
            }
        }

        var rating = queue.Mode == MatchModus.Ranked
            ? (await ratings.GetRatingAsync(playerId, queue.Variant, queue.Type, cancellationToken))?.Rating ?? 1200
            : 0;

        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Join, new(RequestId: Guid.NewGuid(), Queue: queue, Rating: rating), playerId, cancellationToken);

        return JoinedTicket(result);
    }

    /// <inheritdoc />
    public async ValueTask<LobbyTicket?> FindPendingAsync(Guid playerId, Guid queueId, bool renew, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(queueId, Mode: mode, Renew: renew, RenewAt: renew ? clock.GetUtcNow() : null);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Status, command, playerId, cancellationToken);
        return result is { Outcome: CacheOperationOutcome.Ok, Ticket: { } ticket } ? ToTicket(ticket) : null;
    }

    /// <inheritdoc />
    public async ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(ticketOrMatchId, Mode: mode);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Status, command, playerId, cancellationToken);
        return result.Ticket?.MatchId;
    }

    /// <inheritdoc />
    public async Task<bool> LeaveQueueAsync(LobbyTicket ticket, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(ticket.Id, RequestId: Guid.NewGuid(), Mode: mode);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Cancel, command, ticket.PlayerId, cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }

    /// <inheritdoc />
    public async ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(matchOrTicketId, Mode: mode);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Lobby, command, null, cancellationToken);
        if (result.Lobby is not { } lobby || (mode != MatchModus.Unknown && lobby.Queue.Mode != mode))
        {
            return null;
        }

        var queue = lobby.Queue;
        var key = new QueueKey(queue.Variant, queue.Mode, queue.Type, queue.BotLevel);
        // The lobby is a view of the shared cache. Detached records keep players connected to other
        // game servers out of this process's connection registry, which only the hub maintains.
        var connection = new PlayerConnection(lobby.First);
        var createdAt = lobby.ExpiresAt.UtcDateTime - MatchLobby.StartTimeout;
        var restored = new MatchLobby(lobby.Id, key, connection, createdAt);

        if (queue.Mode != MatchModus.Bot)
        {
            var second = new PlayerConnection(lobby.Second);
            if (queue.BotLevel != BotLevel.Unknown)
            {
                second.SetConnectionId(WellKnownBotPlayers.ConnectionId);
            }

            restored.Join(second);
        }

        return restored;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveLobbyAsync(Guid matchId, bool release = false, DateTime? expiredAtUtc = null, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(matchId, Guid.NewGuid(), Release: release, Until: expiredAtUtc);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Retire, command, null, cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasPendingParticipationAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(playerId);
        var result = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Participation, command, null, cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }

    /// <inheritdoc />
    public async ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId, CancellationToken cancellationToken = default)
    {
        var command = new DistLobbyCommand(playerId, Guid.NewGuid(), OtherId: matchId);
        await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Release, command, null, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Guid[]> FindExpiredLobbiesAsync(DateTime utcNow, CancellationToken cancellationToken)
    {
        // One normal-mode worker per process services the shared expiry index for all modes.
        var expired = new List<Guid>();

        if (mode is MatchModus.Normal or MatchModus.Unknown)
        {
            var command = new DistLobbyCommand(Until: utcNow);
            await foreach (var page in PagesAsync(LobbyCommands.Lobbies, command, cancellationToken))
            {
                expired.AddRange(page.Lobbies!.Select(lobby => lobby.Id));
            }
        }

        if (expired.Count > 0)
        {
            // Lobbies awaiting cleanup keep the workers running until they are removed.
            activity.Signal();
        }

        return expired.ToArray();
    }

    /// <inheritdoc />
    public ValueTask ExpireTicketsAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        // MatchQueuedPlayersAsync expires inactive tickets from the same candidate read, saving a Lambda pass per tick.
        // Lambda only expires a ticket after LobbyRules.Inactivity, so a different timeout could not take effect anyway.
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default)
    {
        foreach (var queueMode in new[] { MatchModus.Normal, MatchModus.Ranked }.Where(m => mode == MatchModus.Unknown || mode == m))
        {
            // One candidate read covers every queue of the mode; an idle pass is a single Lambda call.
            var tickets = new List<DistLobbyTicket>();
            var candidates = new DistLobbyCommand(Mode: queueMode);
            await foreach (var page in PagesAsync(LobbyCommands.Candidates, candidates, cancellationToken))
            {
                tickets.AddRange(page.Tickets!);
            }

            if (tickets.Count > 0)
            {
                // Queued tickets keep the workers running until they are paired or expired.
                activity.Signal();
            }

            var now = clock.GetUtcNow();
            var live = new List<DistLobbyTicket>();
            foreach (var ticket in tickets)
            {
                var inactive = now - ticket.LastSeenAt > LobbyRules.Inactivity;
                if (!inactive)
                {
                    live.Add(ticket);
                    continue;
                }

                // Lambda rechecks the inactivity, so a ticket renewed since the read stays queued.
                var expire = new DistLobbyCommand(ticket.Id, Guid.NewGuid());
                await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Expire, expire, null, cancellationToken);
            }

            // Pages list each queue in enqueue order, and grouping keeps that order within a queue.
            foreach (var queue in live.GroupBy(ticket => ticket.Queue))
            {
                await PairQueueAsync(queue.Key, queue.ToList(), cancellationToken);
            }
        }

        if (mode == MatchModus.Normal && clock.GetUtcNow() >= _nextCount)
        {
            var count = 0;
            await foreach (var page in PagesAsync(LobbyCommands.Lobbies, new(), cancellationToken))
            {
                count += page.Lobbies!.Length;
            }

            Volatile.Write(ref lobbyCount.Value, count);
            _nextCount = clock.GetUtcNow().AddSeconds(30);
        }
    }

    private async Task PairQueueAsync(DistLobbyQueue queue, List<DistLobbyTicket> waiting, CancellationToken cancellationToken)
    {
        (BotLevel Level, double Rating)[]? botRatings = null;

        while (waiting.Count > 0)
        {
            var first = waiting[0];
            waiting.RemoveAt(0);

            var second =
                waiting.FirstOrDefault(t => queue.Mode == MatchModus.Normal ||
                LobbyRules.Eligible(first.Rating, first.EnqueuedAt, t.Rating, t.EnqueuedAt, clock.GetUtcNow()));

            var level = BotLevel.Unknown;

            if (second != null)
            {
                waiting.Remove(second);
            }
            else if (queue.Mode == MatchModus.Ranked)
            {
                // Keep the ticket queued for a short grace period so a human opponent can still join. Later tickets
                // were already checked against this one, so they only need to look for each other.
                var botFallbackDue = clock.GetUtcNow() - first.EnqueuedAt >= LobbyRules.RankedBotGrace;
                if (!botFallbackDue)
                {
                    continue;
                }

                botRatings ??= await RankedBotRatings.GetBotRatingsAsync(ratings, queue.Variant, queue.Type, cancellationToken);
                level = RankedBotRatings.SelectBotLevel(first.Rating, botRatings);
            }
            else
            {
                break;
            }

            var pairCommand = new DistLobbyCommand(first.Id, Guid.NewGuid(), OtherId: second?.Id, BotLevel: level);
            DistLobbyResult paired;
            try
            {
                paired = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(LobbyCommands.Pair, pairCommand, null, cancellationToken);
            }
            catch (ArgumentException ex)
            {
                // Lambda rechecks ranked eligibility with its own clock and rejects a pair at a window boundary as
                // Invalid (HTTP 400). Stop this queue only, so the remaining queues of the pass still get matched.
                Log.Information("Pairing tickets {FirstTicket} and {SecondTicket} was rejected: {Reason}", first.Id, second?.Id, ex.Message);
                break;
            }

            if (paired.Outcome != CacheOperationOutcome.Ok)
            {
                // Another worker changed this queue. Rediscover in FIFO order on the next pass.
                break;
            }
        }
    }

    private async IAsyncEnumerable<DistLobbyResult> PagesAsync(string operation, DistLobbyCommand query, [EnumeratorCancellation] CancellationToken token)
    {
        do
        {
            var page = await client.SendAsync<DistLobbyCommand, DistLobbyResult>(operation, query, null, token);
            yield return page;
            query = query with { Cursor = page.Cursor };
        } while (query.Cursor != null);
    }

    private static LobbyTicket JoinedTicket(DistLobbyResult result)
    {
        if (result.Outcome == CacheOperationOutcome.Conflict)
        {
            throw new InvalidOperationException("Player is already participating in another queue or match.");
        }
        return ToTicket(result.Ticket ?? throw new InvalidDataException("Missing joined ticket."));
    }

    private static LobbyTicket ToTicket(DistLobbyTicket ticket)
    {
        var queue = ticket.Queue;
        var queueKey = new QueueKey(queue.Variant, queue.Mode, queue.Type, queue.BotLevel);
        return new(
            ticket.Id,
            ticket.PlayerId,
            queueKey,
            ticket.EnqueuedAt.UtcDateTime,
            ticket.Rating)
        {
            LastSeenUtc = ticket.LastSeenAt.UtcDateTime
        };
    }
}
