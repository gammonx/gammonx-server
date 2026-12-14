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

    private readonly IMatchAnalysisClient _client;
    private readonly IAnalysisCache _cache;
    private readonly MatchAnalysisService _matches;
    private readonly Channel<GameAnalysisJob> _jobs = Channel.CreateBounded<GameAnalysisJob>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly ConcurrentDictionary<(Guid MatchId, Guid GameId), byte> _pending = new();
    private readonly MemoryCache _recent = new(new MemoryCacheOptions { SizeLimit = LocalAnalysisCache.MaxEntries });

    /// <summary>
    /// Initializes a worker for completed game analyses.
    /// </summary>
    /// <param name="client">Analyses the game.</param>
    /// <param name="cache">Stores completed analyses.</param>
    /// <param name="matches">Provides the current analysis version.</param>
    public AnalysisWorker(IMatchAnalysisClient client, IAnalysisCache cache, MatchAnalysisService matches)
    {
        _client = client;
        _cache = cache;
        _matches = matches;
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
        if (!_pending.TryAdd(key, 0))
        {
            return true;
        }

        if (_jobs.Writer.TryWrite(job))
        {
            return true;
        }

        _pending.TryRemove(key, out _);
        return false;
    }

    internal async Task<GameAnalysisPayload?> GetGameAsync(Guid matchId, Guid gameId, CancellationToken cancellationToken)
    {
        var version = await _matches.GetVersionAsync(cancellationToken);
        return await ReadGameAsync(matchId, gameId, version, cancellationToken);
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
        await foreach (var job in _jobs.Reader.ReadAllAsync(stoppingToken))
        {
            var key = (job.MatchId, job.GameId);
            try
            {
                var version = await _matches.GetVersionAsync(stoppingToken);
                var existing = await ReadGameAsync(job.MatchId, job.GameId, version, stoppingToken);
                if (existing != null)
                {
                    continue;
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
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Remember(key, exception);
                Serilog.Log.Warning(exception, "Analysing game {GameId} of match {MatchId} failed.", job.GameId, job.MatchId);
            }
            finally
            {
                _pending.TryRemove(key, out _);
            }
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
}
