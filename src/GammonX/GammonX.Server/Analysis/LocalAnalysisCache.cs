using GammonX.Models.Contracts;

using Microsoft.Extensions.Caching.Memory;

namespace GammonX.Server.Analysis;

/// <summary>
/// Caches match analyses in process memory for the LOCAL cache type.
/// </summary>
/// <remarks>
/// It keeps at most <see cref="MaxEntries"/> matches for <see cref="Retention"/>; a full cache drops new entries
/// until compaction makes room.
/// </remarks>
public sealed class LocalAnalysisCache : IAnalysisCache, IDisposable
{
    /// <summary>
    /// Gets the largest number of cached matches.
    /// </summary>
    public const int MaxEntries = 100;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxEntries });

    /// <summary>
    /// Gets how long an analysis is kept after it was cached.
    /// </summary>
    public static TimeSpan Retention { get; } = TimeSpan.FromHours(24);

    /// <inheritdoc />
    public Task<MatchAnalysisPayload?> GetAsync(Guid matchId, string version, CancellationToken cancellationToken)
    {
        var analysis = _cache.Get<MatchAnalysisPayload>((matchId, version));
        return Task.FromResult(analysis);
    }

    /// <inheritdoc />
    public Task SetAsync(Guid matchId, string version, MatchAnalysisPayload analysis, CancellationToken cancellationToken)
    {
        var options = new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = Retention };
        _cache.Set((matchId, version), analysis, options);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cache.Dispose();
    }
}
