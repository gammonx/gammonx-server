namespace GammonX.Models.Contracts;

/// <summary>
/// Wire identifiers for the distributed analysis cache API. POST commands to <c>/analysis/{operation}</c> with a
/// <see cref="DistAnalysisCommand" /> to receive a <see cref="DistAnalysisResult" />.
/// </summary>
/// <remarks>
/// Both operations can be repeated safely: a put overwrites the entry with the same content.
/// </remarks>
public static class AnalysisCommands
{
    /// <summary>
    /// Reads the cached analysis of <see cref="DistAnalysisCommand.MatchId" /> and <see cref="DistAnalysisCommand.Version" />.
    /// Returns <see cref="CacheOperationOutcome.Missing" /> if none is cached or it has expired.
    /// </summary>
    public const string Get = "get";

    /// <summary>
    /// Caches <see cref="DistAnalysisCommand.Data" /> for <see cref="DistAnalysisCommand.MatchId" /> and
    /// <see cref="DistAnalysisCommand.Version" />, replacing an earlier entry.
    /// </summary>
    public const string Put = "put";

    /// <summary>Gets the command identifiers registered by the analysis cache API.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly([Get, Put]);
}
