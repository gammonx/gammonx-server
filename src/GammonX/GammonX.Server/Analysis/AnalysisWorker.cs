using GammonX.Diagnostics.Server;
using GammonX.Models.Contracts;
using GammonX.Models.History.MAT;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace GammonX.Server.Analysis;

/// <summary>
/// Analyses completed games from live match histories and caches the results for polling clients.
/// </summary>
public sealed class AnalysisWorker : BackgroundService
{
    private const int QueueCapacity = 32;
    private static readonly TimeSpan VersionLifetime = TimeSpan.FromMinutes(5);

    private readonly IMatchAnalysisClient _client;
    private readonly IAnalysisCache _cache;
    private readonly TimeProvider _clock;
    private readonly Channel<QueuedGame> _jobs = Channel.CreateBounded<QueuedGame>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly ConcurrentDictionary<(Guid MatchId, Guid GameId), TaskCompletionSource> _pending = new();
    private readonly ConcurrentDictionary<Guid, MatchEndSnapshot> _ending = new();
    private readonly MemoryCache _recent = new(new MemoryCacheOptions { SizeLimit = LocalAnalysisCache.MaxEntries });
    private int _deferred;
    private CachedVersion? _version;

    internal GameAnalysisCoordinator Coordinator { get; }

    /// <summary>
    /// Initializes a worker for completed game analyses.
    /// </summary>
    /// <param name="client">Analyses the game.</param>
    /// <param name="cache">Stores completed analyses.</param>
    /// <param name="clock">Provides the current time for expiring the cached analysis version.</param>
    /// <param name="options">Provides the maximum Mars inference time for a claim.</param>
    public AnalysisWorker(IMatchAnalysisClient client, IAnalysisCache cache, TimeProvider clock, IOptions<BotServiceOptions> options)
    {
        _client = client;
        _cache = cache;
        _clock = clock;
        Coordinator = new GameAnalysisCoordinator(cache, clock, options.Value.ANALYSIS_TIMEOUT_SECONDS);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        _recent.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var queued in _jobs.Reader.ReadAllAsync(stoppingToken))
            {
                stoppingToken.ThrowIfCancellationRequested();
                ServerMetrics.AnalysisQueueWait.Record(_clock.GetElapsedTime(queued.EnqueuedAt).TotalMilliseconds);
                await AnalyzeGameAsync(queued.Job, stoppingToken);
                await PublishSummaryAsync(queued.Job, stoppingToken);
            }
        }
        finally
        {
            _jobs.Writer.TryComplete();
            _ending.Clear();
            foreach (var key in _pending.Keys)
            {
                CompleteGame(key);
            }
        }
    }

    internal bool TryEnqueueGame(GameAnalysisJob job, MatchEndSnapshot? snapshot = null)
    {
        // A between-round match resignation can attach to a job that is already running.
        if (snapshot != null)
        {
            _ending[job.MatchId] = snapshot;
        }

        var key = (job.MatchId, job.GameId);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(key, completion))
        {
            return true;
        }

        var queued = new QueuedGame(job, _clock.GetTimestamp());
        if (_jobs.Writer.TryWrite(queued))
        {
            return true;
        }

        // Bound waiting writers too. The hub must never wait for Mars while holding a match lease.
        if (Interlocked.Increment(ref _deferred) <= QueueCapacity)
        {
            ServerMetrics.AnalysisDeferred.Add(1);
            _ = WaitForSpaceAsync(queued);
            return true;
        }

        Interlocked.Decrement(ref _deferred);
        ServerMetrics.AnalysisRejected.Add(1);
        Serilog.Log.Warning("Analysis queue saturated for game {GameId} of match {MatchId}.", job.GameId, job.MatchId);
        CompleteGame(key);
        if (snapshot != null)
        {
            _ending.TryRemove(KeyValuePair.Create(job.MatchId, snapshot));
        }
        return false;
    }

    internal bool IsPending(Guid matchId, Guid gameId)
    {
        return _pending.ContainsKey((matchId, gameId));
    }

    internal MatchEndSnapshot? GetPendingMatch(Guid matchId)
    {
        return _ending.GetValueOrDefault(matchId);
    }

    internal Task<MatchAnalysisViewPayload?> GetEventSummaryAsync(Guid matchId, CancellationToken token)
    {
        var recent = _recent.Get<MatchAnalysisViewPayload>(matchId);
        return recent == null ? _cache.GetEventSummaryAsync(matchId, token) : Task.FromResult<MatchAnalysisViewPayload?>(recent);
    }

    internal async Task<GameAnalysisPayload?> GetGameAsync(Guid matchId, Guid gameId, CancellationToken cancellationToken)
    {
        var version = await GetVersionAsync(cancellationToken);
        return await ReadGameAsync(matchId, gameId, version, cancellationToken);
    }

    internal async Task<GameAnalysisPayload?> GetGameForMatchAsync(Guid matchId, Guid gameId, string version, CancellationToken cancellationToken)
    {
        // Capture the pending job before reading the cache so its completion cannot race a cache miss.
        _pending.TryGetValue((matchId, gameId), out var pending);
        var cached = await ReadGameAsync(matchId, gameId, version, cancellationToken);
        if (cached != null || pending == null)
        {
            return cached;
        }

        await pending.Task.WaitAsync(cancellationToken);
        return await ReadGameAsync(matchId, gameId, version, cancellationToken);
    }

    internal async Task<string> GetVersionAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var current = Volatile.Read(ref _version);
        if (current != null && now - current.ReadAt < VersionLifetime)
        {
            return current.Version;
        }

        var version = await _client.GetVersionAsync(cancellationToken);
        var updated = new CachedVersion(version, now);
        Volatile.Write(ref _version, updated);
        return version;
    }

    internal Exception? TakeGameFailure(Guid matchId, Guid gameId)
    {
        var key = (matchId, gameId);
        var failure = _recent.Get<Exception>(key);
        if (failure != null)
        {
            _recent.Remove(key);
        }

        return failure;
    }

    private async Task WaitForSpaceAsync(QueuedGame queued)
    {
        try
        {
            await _jobs.Writer.WriteAsync(queued);
        }
        catch (ChannelClosedException)
        {
            CompleteGame((queued.Job.MatchId, queued.Job.GameId));
        }
        finally
        {
            Interlocked.Decrement(ref _deferred);
        }
    }

    private async Task AnalyzeGameAsync(GameAnalysisJob job, CancellationToken stoppingToken)
    {
        var key = (job.MatchId, job.GameId);
        try
        {
            var version = await GetVersionAsync(stoppingToken);
            var existing = await ReadGameAsync(job.MatchId, job.GameId, version, stoppingToken);
            if (existing != null)
            {
                return;
            }

            var results = await Coordinator.ResolveAsync(job.MatchId, version, [job.GameId],
                game => game.GameId == job.GameId, (_, token) => RequestGameAsync(job, token), stoppingToken);
            Remember((key, version), results[0]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            Remember(key, exception);
            Serilog.Log.Warning(exception, "Analysing game {GameId} of match {MatchId} failed.", job.GameId, job.MatchId);
        }
        finally
        {
            CompleteGame(key);
        }
    }

    private async Task PublishSummaryAsync(GameAnalysisJob job, CancellationToken token)
    {
        if (!_ending.TryGetValue(job.MatchId, out var snapshot) || snapshot.LastGameId != job.GameId)
        {
            return;
        }

        try
        {
            var version = await GetVersionAsync(token);
            // A single reader must never wait for its own queue. Missing games use stored recovery.
            var summary = await snapshot.BuildAsync(version, id => ReadGameAsync(job.MatchId, id, version, token));
            if (summary != null)
            {
                Remember(job.MatchId, summary);
                _ending.TryRemove(KeyValuePair.Create(job.MatchId, snapshot));
                await _cache.SetEventSummaryAsync(summary, token);
            }
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            Serilog.Log.Warning(exception, "Preparing the event summary for match {MatchId} failed.", job.MatchId);
        }
        finally
        {
            _ending.TryRemove(KeyValuePair.Create(job.MatchId, snapshot));
        }
    }

    private async Task<GameAnalysisPayload[]> RequestGameAsync(GameAnalysisJob job, CancellationToken token)
    {
        var parser = new MATParser();
        var binary = parser.EncodeBinary(job.History);
        var request = new AnalyzeGameRequestContract
        {
            History = Convert.ToBase64String(binary),
            MatchLength = job.MatchLength,
            WhitePoints = job.WhitePoints,
            BlackPoints = job.BlackPoints,
        };
        return [await _client.AnalyzeGameAsync(request, token)];
    }

    private void CompleteGame((Guid MatchId, Guid GameId) key)
    {
        if (_pending.TryRemove(key, out var completion))
        {
            completion.TrySetResult();
        }
    }

    private Task<GameAnalysisPayload?> ReadGameAsync(Guid matchId, Guid gameId, string version, CancellationToken cancellationToken)
    {
        var recent = _recent.Get<GameAnalysisPayload>(((matchId, gameId), version));
        return recent == null ? _cache.GetGameAsync(matchId, gameId, version, cancellationToken) : Task.FromResult<GameAnalysisPayload?>(recent);
    }

    private void Remember(object key, object value)
    {
        var options = new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = MatchAnalysisService.CompletedRetention };
        _recent.Set(key, value, options);
    }

    private readonly record struct QueuedGame(GameAnalysisJob Job, long EnqueuedAt);

    private sealed record CachedVersion(string Version, DateTimeOffset ReadAt);
}
