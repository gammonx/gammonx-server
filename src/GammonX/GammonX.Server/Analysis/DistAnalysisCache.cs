using GammonX.Models.Contracts;

using GammonX.Server.Services;

using Newtonsoft.Json;

using System.IO.Compression;
using System.Net;
using System.Text;

namespace GammonX.Server.Analysis;

/// <summary>
/// Caches match and game analyses through the <c>/analysis/{get|put|claim|release}</c> routes of the cache API, for the
/// DISTRIBUTED cache type.
/// </summary>
/// <remarks>
/// An entry is the GZip-compressed analysis JSON. Lambda keeps it for 24 hours and rejects entries above
/// <see cref="MaxDataBytes"/>, so larger analyses are not cached.
/// </remarks>
internal sealed class DistAnalysisCache(CacheHttpClient http) : IAnalysisCache
{
    /// <summary>
    /// Gets the largest compressed analysis the cache API accepts.
    /// </summary>
    internal const int MaxDataBytes = 350 * 1024;

    /// <inheritdoc />
    public Task<MatchAnalysisViewPayload?> GetEventSummaryAsync(Guid matchId, CancellationToken cancellationToken)
    {
        return ReadAsync<MatchAnalysisViewPayload>(matchId, AnalysisCommands.EventSummaryKey, cancellationToken);
    }

    /// <inheritdoc />
    public Task SetEventSummaryAsync(MatchAnalysisViewPayload summary, CancellationToken cancellationToken)
    {
        return WriteAsync(summary.MatchId, AnalysisCommands.EventSummaryKey, summary, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryClaimGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken)
    {
        var key = GameVersionKey(claim.GameId, claim.Version);
        var command = new DistAnalysisCommand(claim.MatchId, key, OwnerId: claim.OwnerId, LeaseSeconds: claim.LeaseSeconds);
        var result = await http.SendAsync<DistAnalysisCommand, DistAnalysisResult>(
            $"analysis/{AnalysisCommands.Claim}", command, null,
            (status, response) => (status, response.Outcome) is (HttpStatusCode.OK, CacheOperationOutcome.Ok)
                or (HttpStatusCode.Conflict, CacheOperationOutcome.Conflict), cancellationToken);
        return result.Outcome == CacheOperationOutcome.Ok;
    }

    /// <inheritdoc />
    public async Task ReleaseGameAsync(GameAnalysisClaim claim, CancellationToken cancellationToken)
    {
        var key = GameVersionKey(claim.GameId, claim.Version);
        var command = new DistAnalysisCommand(claim.MatchId, key, OwnerId: claim.OwnerId);
        try
        {
            await http.SendAsync<DistAnalysisCommand, DistAnalysisResult>(
                $"analysis/{AnalysisCommands.Release}", command, null, Accepts, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Serilog.Log.Warning(exception, "Analysis claim for game {GameId} will expire.", claim.GameId);
        }
    }

    /// <inheritdoc />
    public Task<MatchAnalysisPayload?> GetMatchAsync(Guid matchId, string version, CancellationToken cancellationToken)
    {
        return ReadAsync<MatchAnalysisPayload>(matchId, version, cancellationToken);
    }

    /// <inheritdoc />
    public Task SetMatchAsync(Guid matchId, string version, MatchAnalysisPayload analysis, CancellationToken cancellationToken)
    {
        return WriteAsync(matchId, version, analysis, cancellationToken);
    }

    /// <inheritdoc />
    public Task<GameAnalysisPayload?> GetGameAsync(Guid matchId, Guid gameId, string version, CancellationToken cancellationToken)
    {
        return ReadAsync<GameAnalysisPayload>(matchId, GameVersionKey(gameId, version), cancellationToken);
    }

    /// <inheritdoc />
    public Task SetGameAsync(Guid matchId, Guid gameId, string version, GameAnalysisPayload analysis, CancellationToken cancellationToken)
    {
        return WriteAsync(matchId, GameVersionKey(gameId, version), analysis, cancellationToken);
    }

    private async Task<T?> ReadAsync<T>(Guid matchId, string version, CancellationToken cancellationToken) where T : ResponsePayload
    {
        try
        {
            var command = new DistAnalysisCommand(matchId, version);
            var result = await http.SendAsync<DistAnalysisCommand, DistAnalysisResult>(
                $"analysis/{AnalysisCommands.Get}", command, null, Accepts, cancellationToken);

            var isHit = result.Outcome == CacheOperationOutcome.Ok && result.Data != null;
            return isHit ? Decompress<T>(result.Data!) : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Serilog.Log.Warning(exception, "Reading the cached analysis of match {MatchId} failed.", matchId);
            return null;
        }
    }

    private async Task WriteAsync(Guid matchId, string version, ResponsePayload analysis, CancellationToken cancellationToken)
    {
        var data = Compress(analysis);
        if (data.Length > MaxDataBytes)
        {
            Serilog.Log.Warning("The analysis of match {MatchId} has {Bytes} bytes compressed and is not cached.", matchId, data.Length);
            return;
        }

        try
        {
            var command = new DistAnalysisCommand(matchId, version, Convert.ToBase64String(data));
            await http.SendAsync<DistAnalysisCommand, DistAnalysisResult>(
                $"analysis/{AnalysisCommands.Put}", command, null, Accepts, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Serilog.Log.Warning(exception, "Caching the analysis of match {MatchId} failed.", matchId);
        }
    }

    private static string GameVersionKey(Guid gameId, string version)
    {
        return $"game:{gameId:N}:{version}";
    }

    private static bool Accepts(HttpStatusCode status, DistAnalysisResult result)
    {
        return (status, result.Outcome) is (HttpStatusCode.OK, CacheOperationOutcome.Ok) or (HttpStatusCode.NotFound, CacheOperationOutcome.Missing);
    }

    private static byte[] Compress(ResponsePayload analysis)
    {
        var json = JsonConvert.SerializeObject(analysis);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
        {
            gzip.Write(bytes);
        }

        return output.ToArray();
    }

    private static T? Decompress<T>(string data) where T : ResponsePayload
    {
        using var input = new MemoryStream(Convert.FromBase64String(data));
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var json = reader.ReadToEnd();
        return JsonConvert.DeserializeObject<T>(json);
    }
}
