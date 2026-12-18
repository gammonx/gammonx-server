namespace GammonX.Models.Contracts;

/// <summary>
/// Wire identifiers for the distributed analysis cache API. POST commands to <c>/analysis/{operation}</c> with a
/// <see cref="DistAnalysisCommand" /> to receive a <see cref="DistAnalysisResult" />.
/// </summary>
/// <remarks>
/// Requests may be repeated. A claim is identified by its owner so a delayed release cannot clear a newer claim.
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

    /// <summary>Acquires a time-limited claim for one game or returns a conflict.</summary>
    public const string Claim = "claim";

    /// <summary>Releases a claim only if the owner still matches.</summary>
    public const string Release = "release";

    /// <summary>Identifies the short-lived, decision-free result of a match-end event.</summary>
    public const string EventSummaryKey = "event-summary";

    /// <summary>Gets the lifetime of a match-end summary.</summary>
    public static TimeSpan EventSummaryLifetime { get; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets the command identifiers registered by the analysis cache API.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly([Get, Put, Claim, Release]);
}
