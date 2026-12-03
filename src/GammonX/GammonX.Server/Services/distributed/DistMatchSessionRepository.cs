using GammonX.Models.Contracts;

using GammonX.Server.Contracts;
using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Leases detached match state and publishes it against its committed revision.
/// </summary>
internal sealed class DistMatchSessionRepository(
    [FromKeyedServices(typeof(SessionCommands))] IDistCacheClient client,
    GameSessionFactory games,
    IPlayerConnectionRepository connections) 
    : IMatchSessionRepository
{
    /// <inheritdoc />
    public int Count => client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Count, new(), null, CancellationToken.None).GetAwaiter().GetResult().Count;

    /// <inheritdoc />
    public async ValueTask<IMatchSessionModel?> GetAsync(Guid matchId)
    {
        return (await LoadAsync(matchId, CancellationToken.None)).Match;
    }

    /// <inheritdoc />
    public async ValueTask<IMatchSessionModel?> GetPlayersMatchAsync(Guid playerId)
    {
        if (playerId == Guid.Empty)
        {
            return null;
        }
        var result = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Player, new(playerId), null, CancellationToken.None);
        if (result.MatchId is not Guid id)
        {
            return null;
        }
        var match = await GetAsync(id);
        return match?.Player1.Id == playerId || match?.Player2.Id == playerId ? match : null;
    }

    /// <inheritdoc />
    public async Task<IMatchSessionLease> AcquireStateAsync(Guid matchId, CancellationToken cancellationToken = default)
    {
        var (match, revision) = await LoadAsync(matchId, cancellationToken);
        return new DistLease(this, matchId, match, revision, cancellationToken);
    }

    internal async Task<bool> PublishAsync(MatchSession match, long revision, CancellationToken token)
    {
        var state = match.Capture();
        foreach (var game in state.Games)
        {
            foreach (var entries in game.Events.Chunk(GameHistoryChunk.MaxEvents).Reverse())
            {
                var chunk = new GameHistoryChunk(entries, game.HistoryHead);
                var hash = chunk.Address();
                var staged = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, new(match.Id, Hash: hash, History: chunk), null, token);
                if (staged.Outcome != CacheOperationOutcome.Ok)
                {
                    throw new InvalidDataException("Could not persist game history.");
                }
                game.HistoryHead = hash;
            }
            game.Events = [];
        }
        var result = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Commit, new(match.Id, revision, state), null, token);
        return result.Outcome switch
        {
            CacheOperationOutcome.Ok => true,
            CacheOperationOutcome.Conflict => false,
            _ => throw new InvalidDataException("Game history missing at commit.")
        };
    }

    private async Task<(MatchSession? Match, long Revision)> LoadAsync(Guid id, CancellationToken token)
    {
        var result = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Read, new(id), null, token);
        if (result.Outcome == CacheOperationOutcome.Missing)
        {
            return (null, result.Revision);
        }
        var state = result.State;
        if (state == null || state.Id != id)
        {
            throw new InvalidDataException("Unexpected match identity.");
        }
        foreach (var game in state.Games)
        {
            var events = new List<BoardEvent>();
            var next = game.HistoryHead;
            while (next != null)
            {
                var read = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.ReadHistory, new(id, Hash: next), null, token);
                var chunk = read.History;
                if (chunk == null || chunk.Address() != next)
                {
                    throw new InvalidDataException("Missing or corrupt game history.");
                }
                events.AddRange(chunk.Events);
                next = chunk.Next;
            }
            game.Events = events.ToArray();
        }
        var match = MatchSessionFactory.Restore(state, games);
        match.Player1.BindConnection(connections);
        match.Player2.BindConnection(connections);
        return (match, result.Revision);
    }

    /// <inheritdoc />
    private sealed class DistLease(
        DistMatchSessionRepository owner, 
        Guid id, 
        MatchSession? match,
        long revision, 
        CancellationToken token) 
        : IMatchSessionLease
    {
        private bool _disposed;

        /// <inheritdoc />
        public IMatchSessionModel? Get()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return match;
        }

        /// <inheritdoc />
        public ValueTask<IMatchSessionModel> GetOrCreateAsync(QueueKey queueKey)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            match ??= (MatchSession)owner.Create(id, queueKey);
            return ValueTask.FromResult<IMatchSessionModel>(match);
        }

        /// <inheritdoc />
        public async ValueTask<bool> CommitAsync()
        {
            if (Get() == null || !await owner.PublishAsync(match!, revision + 1, token))
            {
                return false;
            }
            revision++;
            return true;
        }

        /// <inheritdoc />
        public async ValueTask<bool> TryRemoveAsync()
        {
            if (Get() == null)
            {
                return false;
            }
            var result = await owner.RemoveAsync(id, revision, token);
            if (result.Outcome != CacheOperationOutcome.Ok)
            {
                return false;
            }
            match = null;
            revision = result.Revision;
            return true;
        }

        /// <inheritdoc />
        public bool HasStarted() => Get()?.StartedAt != null;
        
        /// <inheritdoc />
        public bool IsBotPlayer(Guid playerId) => Seat(playerId).IsBot;
        
        /// <inheritdoc />
        public string GetPlayerConnectionId(Guid playerId) => Seat(playerId).ConnectionId;
        
        /// <inheritdoc />
        public bool IsWhite(Guid callingPlayerId) => Seat(callingPlayerId) == match!.Player1;
        
        /// <inheritdoc />
        public Guid GetOtherPlayerId(Guid callingPlayerId) => IsWhite(callingPlayerId) ? match!.Player2.Id : match!.Player1.Id;
        
        /// <inheritdoc />
        public EventGameStatePayload? ReadGameState(Guid callingPlayerId) => Get()?.GetGameState(callingPlayerId);
        
        /// <inheritdoc />
        public EventMatchStatePayload? ReadMatchState(Guid callingPlayerId) => Get()?.ToPayload(callingPlayerId);

        /// <inheritdoc />
        public Guid GetCallingPlayerId(string connectionId)
        {
            var current = Get();
            if (current != null && !string.IsNullOrEmpty(connectionId))
            {
                if (current.Player1.ConnectionId == connectionId)
                {
                    return current.Player1.Id;
                }
                if (current.Player2.ConnectionId == connectionId)
                {
                    return current.Player2.Id;
                }
            }
            throw new InvalidOperationException("The calling player is not part of the match session.");
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            _disposed = true;
            match = null;
            return ValueTask.CompletedTask;
        }

        private MatchPlayerModel Seat(Guid playerId)
        {
            var current = Get() ?? throw new InvalidOperationException("Match not found.");
            if (current.Player1.Id == playerId)
            {
                return current.Player1;
            }
            if (current.Player2.Id == playerId)
            {
                return current.Player2;
            }
            throw new InvalidOperationException("The calling player is not part of the match session.");
        }
    }

    private IMatchSessionModel Create(Guid id, QueueKey key)
    {
        return new MatchSessionFactory(games).Create(id, key);
    }

    private Task<DistSessionResult> RemoveAsync(Guid id, long revision, CancellationToken token)
    {
        return client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Remove, new(id, revision), null, token);
    }
}
