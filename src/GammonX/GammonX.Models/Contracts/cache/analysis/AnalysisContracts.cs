using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents a request to the distributed analysis cache.
/// </summary>
/// <param name="MatchId">The analysed match.</param>
/// <param name="Version">The analysis version the entry was computed with.</param>
/// <param name="Data">The base64 string of the GZip-compressed analysis JSON; set for <see cref="AnalysisCommands.Put" /> only.</param>
/// <param name="OwnerId">The unique attempt claiming or releasing the game.</param>
/// <param name="LeaseSeconds">The lifetime of a claim, including time for the cache write.</param>
public sealed record DistAnalysisCommand(
    Guid MatchId,
    string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OwnerId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LeaseSeconds = null);

/// <summary>
/// Represents the result of a distributed analysis cache request.
/// </summary>
/// <param name="Outcome">The outcome of the request.</param>
/// <param name="Data">The base64 string of the GZip-compressed analysis JSON of a cache hit; otherwise <c>null</c>.</param>
public sealed record DistAnalysisResult(
    CacheOperationOutcome Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null)
    : DistResultBase(Outcome);
