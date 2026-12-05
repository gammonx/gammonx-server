using GammonX.Diagnostics.Server;

using GammonX.Models.Contracts;

using GammonX.Server.Contracts;
using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Leases detached match state and publishes it against its committed revision.
/// </summary>
internal sealed class DistMatchSessionRepository(
    [FromKeyedServices(typeof(SessionCommands))] IDistCacheClient client,
    IGameSessionFactory games,
    IPlayerConnectionRepository connections)
    : IMatchSessionRepository
{
    // Serializes leases of one match within this process, like LocalMatchSessionRepository.
    // Commands from other game servers are still detected by the revision check at commit.
    private readonly Dictionary<Guid, MatchGate> _gates = new();

    private int _count;

    /// <inheritdoc />
    public int Count => Volatile.Read(ref _count);

    /// <inheritdoc />
    public async ValueTask<IMatchSessionModel?> GetAsync(Guid matchId, CancellationToken cancellationToken = default)
    {
        return (await LoadAsync(matchId, cancellationToken)).Match;
    }

    /// <inheritdoc />
    public async ValueTask<IMatchSessionModel?> GetPlayersMatchAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return null;
        }
        var result = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.Player, new(playerId), null, cancellationToken);
        if (result.MatchId is not Guid id)
        {
            return null;
        }
        var match = await GetAsync(id, cancellationToken);
        return match?.Player1.Id == playerId || match?.Player2.Id == playerId ? match : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Waits for other leases of the same match in this process before loading, so the loaded revision
    /// includes their commits. Acquisition is not reentrant; pass the lease to helpers instead.
    /// </remarks>
    public async Task<IMatchSessionLease> AcquireStateAsync(Guid matchId, CancellationToken cancellationToken = default)
    {
        var gate = EnterGate(matchId);
        try
        {
            using (ServerMetrics.Measure(ServerMetrics.LeaseWait))
            {
                await gate.Semaphore.WaitAsync(cancellationToken);
            }
        }
        catch
        {
            LeaveGate(matchId, gate, acquired: false);
            throw;
        }

        try
        {
            var (match, revision, pages) = await LoadAsync(matchId, cancellationToken);
            return new DistLease(this, matchId, match, revision, pages, gate, cancellationToken);
        }
        catch
        {
            LeaveGate(matchId, gate, acquired: true);
            throw;
        }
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

    internal async Task<int?> ClaimPublicationAsync(Guid id, CancellationToken token)
    {
        var result = await SendAsync(SessionCommands.ClaimResult, new(id), token);
        return result.Outcome == CacheOperationOutcome.Ok ? result.Attempt : null;
    }

    internal async Task<MatchSession> LoadPublicationAsync(TerminalSessionResult publication, CancellationToken token)
    {
        var (match, _, _) = await LoadAsync(publication.MatchId, token, publication.Revision);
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
        ISet<string>? storedPages = null)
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
                // Pages are content-addressed, so a page this lease already read or wrote is stored with these bytes.
                // This skips rewriting every finished game on each commit.
                var alreadyStored = storedPages?.Contains(hash) == true;
                if (!alreadyStored)
                {
                    var write = new DistSessionCommand(match.Id, Hash: hash, History: chunk);
                    var staged = await client.SendAsync<DistSessionCommand, DistSessionResult>(SessionCommands.WriteHistory, write, null, token);
                    // Another writer retired the session. The commit would lose the same race, so report it as one.
                    if (staged.Outcome == CacheOperationOutcome.Conflict)
                    {
                        return staged;
                    }

                    if (staged.Outcome != CacheOperationOutcome.Ok)
                    {
                        throw new InvalidDataException("Could not persist game history.");
                    }

                    storedPages?.Add(hash);
                }

                game.HistoryHead = hash;
            }
            game.Events = [];
        }
        var command = new DistSessionCommand(match.Id, revision, state, RequestId: requestId, Deadline: deadline);
        var result = await MutateAsync(SessionCommands.Commit, command, token);
        if (result.Outcome == CacheOperationOutcome.Missing)
        {
            throw new InvalidDataException("Game history missing at commit.");
        }

        return result;
    }

    private async Task<(MatchSession? Match, long Revision, HashSet<string> Pages)> LoadAsync(Guid id, CancellationToken token, long revision = 0)
    {
        var pages = new HashSet<string>(StringComparer.Ordinal);
        var result = await SendAsync(SessionCommands.Read, new(id, revision), token);
        if (result.Outcome == CacheOperationOutcome.Missing)
        {
            return (null, result.Revision, pages);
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
                pages.Add(next);
                next = chunk.Next;
            }
            game.Events = events.ToArray();
        }
        var match = MatchSessionFactory.Restore(state, games);
        match.Player1.BindConnection(connections);
        match.Player2.BindConnection(connections);
        return (match, result.Revision, pages);
    }

    /// <inheritdoc />
    private sealed class DistLease(
        DistMatchSessionRepository owner,
        Guid id,
        MatchSession? match,
        long revision,
        HashSet<string> storedPages,
        MatchGate gate,
        CancellationToken token)
        : IDistributedMatchSessionLease
    {
        private readonly ServerMetrics.DurationScope _holdMeasurement = ServerMetrics.Measure(ServerMetrics.LeaseHold);
        private bool _disposed;
        private bool _retired;
        private bool _committed;
        private SessionDeadlineFence? _deadline;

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
            var outcome = await CommitCoreAsync();
            return outcome == CacheOperationOutcome.Ok;
        }

        /// <inheritdoc />
        /// <exception cref="MatchSessionConflictException">The committed revision changed since this lease loaded it.</exception>
        public async ValueTask CommitAsync()
        {
            var outcome = await CommitCoreAsync();
            if (outcome == CacheOperationOutcome.Conflict)
            {
                throw new MatchSessionConflictException(beforeFirstCommit: !_committed);
            }

            if (outcome != CacheOperationOutcome.Ok)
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

        private async ValueTask<bool> RemoveAsync(bool unstartedOnly, DateTime? expiredAtUtc)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_retired || (!unstartedOnly && match == null))
            {
                return false;
            }

            var command = new DistSessionCommand(id, revision, RequestId: Guid.NewGuid(), UnstartedOnly: unstartedOnly,
                ExpiredAtUtc: expiredAtUtc, Deadline: _deadline);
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
        public bool HasStarted()
        {
            return Get()?.StartedAt != null;
        }

        /// <inheritdoc />
        public bool IsBotPlayer(Guid playerId)
        {
            return Seat(playerId).IsBot;
        }

        /// <inheritdoc />
        public string GetPlayerConnectionId(Guid playerId)
        {
            return Seat(playerId).ConnectionId;
        }

        /// <inheritdoc />
        public bool IsWhite(Guid callingPlayerId)
        {
            return Seat(callingPlayerId) == match!.Player1;
        }

        /// <inheritdoc />
        public Guid GetOtherPlayerId(Guid callingPlayerId)
        {
            return IsWhite(callingPlayerId) ? match!.Player2.Id : match!.Player1.Id;
        }

        /// <inheritdoc />
        public EventGameStatePayload? ReadGameState(Guid callingPlayerId)
        {
            return Get()?.GetGameState(callingPlayerId);
        }

        /// <inheritdoc />
        public EventMatchStatePayload? ReadMatchState(Guid callingPlayerId)
        {
            return Get()?.ToPayload(callingPlayerId);
        }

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
            if (!_disposed)
            {
                _disposed = true;
                match = null;
                owner.LeaveGate(id, gate, acquired: true);
                _holdMeasurement.Dispose();
            }

            return ValueTask.CompletedTask;
        }

        private async ValueTask<CacheOperationOutcome?> CommitCoreAsync()
        {
            if (Get() == null || _retired)
            {
                return null;
            }

            var result = await owner.PublishAsync(match!, revision, Guid.NewGuid(), token, _deadline, storedPages);
            if (result.Outcome != CacheOperationOutcome.Ok)
            {
                return result.Outcome;
            }

            revision = result.Revision;
            _committed = true;
            _retired = match!.EndedAt.HasValue;
            _deadline = null;
            return CacheOperationOutcome.Ok;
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

    private MatchGate EnterGate(Guid matchId)
    {
        lock (_gates)
        {
            if (!_gates.TryGetValue(matchId, out var gate))
            {
                gate = new MatchGate();
                _gates.Add(matchId, gate);
            }

            // Count waiters too, so the gate cannot be removed and recreated while someone still waits on it.
            gate.Users++;
            return gate;
        }
    }

    private void LeaveGate(Guid matchId, MatchGate gate, bool acquired)
    {
        lock (_gates)
        {
            if (acquired)
            {
                gate.Semaphore.Release();
            }

            gate.Users--;
            if (gate.Users == 0)
            {
                _gates.Remove(matchId);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class MatchGate
    {
        /// <summary>
        /// Gets the semaphore that grants one lease of the match at a time.
        /// </summary>
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>
        /// Gets or sets the number of current holders and waiters.
        /// </summary>
        public int Users { get; set; }
    }
}
