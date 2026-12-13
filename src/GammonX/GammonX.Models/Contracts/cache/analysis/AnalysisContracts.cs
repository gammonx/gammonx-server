using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents a request to the distributed analysis cache.
/// </summary>
/// <param name="MatchId">The analysed match.</param>
/// <param name="Version">The analysis version the entry was computed with.</param>
/// <param name="Data">The base64 string of the GZip-compressed analysis JSON; set for <see cref="AnalysisCommands.Put" /> only.</param>
public sealed record DistAnalysisCommand(
    Guid MatchId,
    string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null);

/// <summary>
/// Represents the result of a distributed analysis cache request.
/// </summary>
/// <param name="Outcome">The outcome of the request.</param>
/// <param name="Data">The base64 string of the GZip-compressed analysis JSON of a cache hit; otherwise <c>null</c>.</param>
public sealed record DistAnalysisResult(
    CacheOperationOutcome Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null)
    : DistResultBase(Outcome);
