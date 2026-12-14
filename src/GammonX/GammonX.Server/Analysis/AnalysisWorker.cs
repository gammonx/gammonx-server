using GammonX.Models.Contracts;
using GammonX.Models.History.MAT;

using Microsoft.Extensions.Caching.Memory;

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
    private readonly Channel<GameAnalysisJob> _jobs = Channel.CreateBounded<GameAnalysisJob>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly ConcurrentDictionary<(Guid MatchId, Guid GameId), TaskCompletionSource> _pending = new();
    private readonly MemoryCache _recent = new(new MemoryCacheOptions { SizeLimit = LocalAnalysisCache.MaxEntries });
    private CachedVersion? _version;

    /// <summary>
    /// Initializes a worker for completed game analyses.
    /// </summary>
    /// <param name="client">Analyses the game.</param>
    /// <param name="cache">Stores completed analyses.</param>
    /// <param name="clock">Provides the current time for expiring the cached analysis version.</param>
    public AnalysisWorker(IMatchAnalysisClient client, IAnalysisCache cache, TimeProvider clock)
    {
        _client = client;
        _cache = cache;
        _clock = clock;
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        _recent.Dispose();
    }

    internal bool TryEnqueueGame(GameAnalysisJob job)
    {
        var key = (job.MatchId, job.GameId);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(key, completion))
        {
            return true;
        }

        if (_jobs.Writer.TryWrite(job))
        {
            return true;
        }

        CompleteGame(key);
        return false;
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
        Volatile.Write(ref _version, new CachedVersion(version, now));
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

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _jobs.Reader.ReadAllAsync(stoppingToken))
            {
                await AnalyzeGameAsync(job, stoppingToken);
            }
        }
        finally
        {
            _jobs.Writer.TryComplete();
            foreach (var key in _pending.Keys)
            {
                CompleteGame(key);
            }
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

            var binary = new MATParser().EncodeBinary(job.History);
            var request = new AnalyzeGameRequestContract
            {
                History = Convert.ToBase64String(binary),
                MatchLength = job.MatchLength,
                WhitePoints = job.WhitePoints,
                BlackPoints = job.BlackPoints,
            };
            var analysis = await _client.AnalyzeGameAsync(request, stoppingToken);
            await _cache.SetGameAsync(job.MatchId, job.GameId, version, analysis, stoppingToken);
            Remember((key, version), analysis);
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

    private sealed record CachedVersion(string Version, DateTimeOffset ReadAt);
}
