using GammonX.Models.Contracts;

namespace GammonX.Server.Analysis;

/// <summary>
/// Shares game work between event workers and stored match requests, including on different hosts.
/// </summary>
internal sealed class GameAnalysisCoordinator(IAnalysisCache cache, TimeProvider clock, int analysisTimeoutSeconds)
{
    private readonly int _leaseSeconds = analysisTimeoutSeconds + 30;

    internal async Task<GameAnalysisPayload[]> ResolveAsync(
        Guid matchId,
        string version,
        Guid[] missing,
        Func<GameAnalysisPayload, bool> valid,
        Func<Guid[], CancellationToken, Task<GameAnalysisPayload[]>> analyze,
        CancellationToken token)
    {
        var started = clock.GetTimestamp();
        var results = new Dictionary<Guid, GameAnalysisPayload>();
        var delay = TimeSpan.FromMilliseconds(200);
        while (results.Count < missing.Length)
        {
            var claims = new List<GameAnalysisClaim>();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(_leaseSeconds - 5));
            try
            {
                // Never wait for a peer while holding a claim. Two hosts can split a batch.
                foreach (var id in missing.Where(id => !results.ContainsKey(id)))
                {
                    var claim = new GameAnalysisClaim(matchId, id, version, Guid.NewGuid(), _leaseSeconds);
                    if (await cache.TryClaimGameAsync(claim, budget.Token))
                    {
                        claims.Add(claim);
                    }

                    // A peer may have published and released between the first miss and our claim.
                    var cached = await cache.GetGameAsync(matchId, id, version, budget.Token);
                    if (cached != null && cached.GameId == id && valid(cached))
                    {
                        results.Add(id, cached);
                    }
                }

                var owned = claims.Select(claim => claim.GameId).Where(id => !results.ContainsKey(id)).ToArray();
                if (owned.Length > 0)
                {
                    var games = await analyze(owned, budget.Token);
                    var ids = games.Select(game => game.GameId).ToHashSet();
                    if (games.Length != owned.Length || !ids.SetEquals(owned) || !games.All(valid))
                    {
                        throw new AnalysisUnavailableException("Unexpected game analysis result.", MatchAnalysisService.PendingRetryAfter);
                    }

                    foreach (var game in games)
                    {
                        results.Add(game.GameId, game);
                        await cache.SetGameAsync(matchId, game.GameId, version, game, budget.Token);
                    }
                }
            }
            finally
            {
                await Task.WhenAll(claims.Select(claim => cache.ReleaseGameAsync(claim, token)));
            }

            if (results.Count < missing.Length)
            {
                if (clock.GetElapsedTime(started).TotalSeconds > _leaseSeconds + 5)
                {
                    throw new AnalysisUnavailableException("Another host is analysing this game.", MatchAnalysisService.PendingRetryAfter);
                }

                await Task.Delay(delay, clock, token);
                delay = TimeSpan.FromMilliseconds(Math.Min(2000, delay.TotalMilliseconds * 2));
            }
        }

        return missing.Select(id => results[id]).ToArray();
    }
}
