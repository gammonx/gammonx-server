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
    private int _count;

    /// <inheritdoc />
    public int Count => Volatile.Read(ref _count);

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

    internal async Task RefreshCountAsync(CancellationToken token)
    {
        var result = await SendAsync(SessionCommands.Count, new(), token);
        Volatile.Write(ref _count, result.Count);
    }

    internal Task<DistSessionResult> ListPublicationsAsync(Guid cursor, CancellationToken token)
    {
        return SendAsync(SessionCommands.Results, new(cursor), token);
    }

    internal async Task<MatchSession> LoadPublicationAsync(TerminalSessionResult publication, CancellationToken token)
    {
        var (match, _) = await LoadAsync(publication.MatchId, token, publication.Revision);
        return match ?? throw new InvalidDataException("Missing source revision for pending result.");
    }

    internal async Task AcknowledgePublicationAsync(Guid id, CancellationToken token)
    {
        await SendAsync(SessionCommands.AcknowledgeResult, new(id), token);
    }

    internal async Task<DistSessionResult> PublishAsync(
        MatchSession match,
        long revision,
        Guid requestId,
        CancellationToken token,
        SessionDeadlineFence? deadline = null,
        SessionDisconnectFence[]? disconnects = null)
    {
        if (match.StartedAt != null)
        {
            match.IsMatchOver();
        }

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
        var command = new DistSessionCommand(match.Id, revision, state, RequestId: requestId, Deadline: deadline, Disconnects: disconnects);
        var result = await MutateAsync(SessionCommands.Commit, command, token);
        if (result.Outcome == CacheOperationOutcome.Missing)
        {
            throw new InvalidDataException("Game history missing at commit.");
        }

        return result;
    }

    private async Task<(MatchSession? Match, long Revision)> LoadAsync(Guid id, CancellationToken token, long revision = 0)
    {
        var result = await SendAsync(SessionCommands.Read, new(id, revision), token);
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
        : IDistributedMatchSessionLease
    {
        private bool _disposed;
        private bool _retired;
        private SessionDeadlineFence? _deadline;
        private List<SessionDisconnectFence>? _disconnects;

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
        public async ValueTask<bool> TryCommitAsync()
        {
            if (Get() == null || _retired)
            {
                return false;
            }

            var result = await owner.PublishAsync(match!, revision, Guid.NewGuid(), token, _deadline, _disconnects?.ToArray());
            if (result.Outcome != CacheOperationOutcome.Ok)
            {
                return false;
            }

            revision = result.Revision;
            _retired = match!.EndedAt.HasValue;
            _deadline = null;
            _disconnects = null;
            return true;
        }

        /// <inheritdoc />
        public async ValueTask CommitAsync()
        {
            if (!await TryCommitAsync())
            {
                throw new InvalidOperationException("Failed to commit the match session.");
            }
        }

        /// <inheritdoc />
        public async ValueTask<bool> TryRemoveAsync()
        {
            return await RemoveAsync(false, null);
        }

        /// <inheritdoc />
        public async ValueTask<bool> TryAbandonLobbyAsync(DateTime? expiredAtUtc)
        {
            return await RemoveAsync(true, expiredAtUtc);
        }

        /// <inheritdoc />
        public void RequireDeadline(SessionDeadlineFence deadline)
        {
            _deadline = deadline;
        }

        /// <inheritdoc />
        public void RequireDisconnected(SessionDisconnectFence disconnect)
        {
            _disconnects ??= [];
            _disconnects.Add(disconnect);
        }

        private async ValueTask<bool> RemoveAsync(bool unstartedOnly, DateTime? expiredAtUtc)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_retired || (!unstartedOnly && match == null))
            {
                return false;
            }

            var command = new DistSessionCommand(id, revision, RequestId: Guid.NewGuid(), UnstartedOnly: unstartedOnly,
                ExpiredAtUtc: expiredAtUtc, Deadline: _deadline, Disconnects: _disconnects?.ToArray());
            var result = await owner.MutateAsync(SessionCommands.Remove, command, token);
            if (result.Outcome != CacheOperationOutcome.Ok)
            {
                return false;
            }
            match = null;
            revision = result.Revision;
            _retired = true;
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

    internal async Task<DistSessionResult> MutateAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await SendAsync(operation, command, token);
        }
        catch (Exception ex) when (CacheHttpClient.Ambiguous(ex))
        {
            // The caller may have disconnected after DynamoDB committed. Check the receipt with a separate deadline.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var receipt = await SendAsync(SessionCommands.ReadMutation, new(command.Id, RequestId: command.RequestId), deadline.Token);
            if (receipt.Outcome == CacheOperationOutcome.Ok)
            {
                return receipt;
            }

            throw;
        }
    }

    private Task<DistSessionResult> SendAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        return client.SendAsync<DistSessionCommand, DistSessionResult>(operation, command, null, token);
    }
}
