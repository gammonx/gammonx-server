namespace GammonX.Models.Contracts;

/// <summary>
/// Domain result returned by a lobby operation.
/// </summary>
public enum CacheOperationOutcome
{
    /// <summary>The operation completed.</summary>
    Ok,
    /// <summary>No current record belongs to this caller.</summary>
    Missing,
    /// <summary>The ticket exceeded the inactivity limit.</summary>
    Expired,
    /// <summary>The ticket already has a match.</summary>
    Matched,
    /// <summary>A competing transition or incompatible join won.</summary>
    Conflict,
    /// <summary>The request fields or cursor are invalid.</summary>
    Invalid,
    /// <summary>A required service or participant identity was absent.</summary>
    Unauthorized
}

public record DistResultBase([property: System.Text.Json.Serialization.JsonRequired] CacheOperationOutcome Outcome);