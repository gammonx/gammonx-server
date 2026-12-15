using GammonX.Models.Contracts;

using Microsoft.Extensions.Caching.Memory;

namespace GammonX.Server.Analysis;

/// <summary>
/// Caches match and game analyses in process memory for the LOCAL cache type.
/// </summary>
/// <remarks>
/// It keeps at most <see cref="MaxEntries"/> entries for <see cref="Retention"/>; a full cache drops new entries
/// until compaction makes room.
/// </remarks>
public sealed class LocalAnalysisCache : IAnalysisCache, IDisposable
{
    /// <summary>
    /// Gets the largest number of cached analyses.
    /// </summary>
    public const int MaxEntries = 100;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxEntries });
    private readonly Dictionary<(Guid, Guid, string), (Guid Owner, DateTimeOffset Until)> _claims = [];


    /// <summary>
    /// Gets how long an analysis is kept after it was cached.
    /// </summary>
    public static TimeSpan Retention { get; } = TimeSpan.FromHours(24);

    /// <inheritdoc />
    public Task<MatchAnalysisViewPayload?> GetEventSummaryAsync(Guid matchId, CancellationToken cancellationToken)
    {
        return Task.FromResult(_cache.Get<MatchAnalysisViewPayload>(matchId));
    }

    /// <inheritdoc />
    public Task SetEventSummaryAsync(MatchAnalysisViewPayload summary, CancellationToken cancellationToken)
    {
        var options = new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = AnalysisCommands.EventSummaryLifetime };
        _cache.Set(summary.MatchId, summary, options);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> TryClaimGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken)
    {
        var key = (claim.MatchId, claim.GameId, claim.Version);
        lock (_claims)
        {
            var now = DateTimeOffset.UtcNow;
            if (_claims.TryGetValue(key, out var current) && current.Until > now && current.Owner != claim.OwnerId)
            {
                return Task.FromResult(false);
            }

            _claims[key] = (claim.OwnerId, now.AddSeconds(claim.LeaseSeconds));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task ReleaseGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken)
    {
        var key = (claim.MatchId, claim.GameId, claim.Version);
        lock (_claims)
        {
            if (_claims.TryGetValue(key, out var current) && current.Owner == claim.OwnerId)
            {
                _claims.Remove(key);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<MatchAnalysisPayload?> GetMatchAsync(Guid matchId, string version, CancellationToken cancellationToken)
    {
        var analysis = _cache.Get<MatchAnalysisPayload>((matchId, version));
        return Task.FromResult(analysis);
    }

    /// <inheritdoc />
    public Task SetMatchAsync(Guid matchId, string version, MatchAnalysisPayload analysis, CancellationToken cancellationToken)
    {
        Set((matchId, version), analysis);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<GameAnalysisPayload?> GetGameAsync(Guid matchId, Guid gameId, string version, CancellationToken cancellationToken)
    {
        var analysis = _cache.Get<GameAnalysisPayload>((matchId, gameId, version));
        return Task.FromResult(analysis);
    }

    /// <inheritdoc />
    public Task SetGameAsync(Guid matchId, Guid gameId, string version, GameAnalysisPayload analysis, CancellationToken cancellationToken)
    {
        Set((matchId, gameId, version), analysis);
        return Task.CompletedTask;
    }

    private void Set(object key, ResponsePayload analysis)
    {
        var options = new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = Retention };
        _cache.Set(key, analysis, options);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cache.Dispose();
    }
}
