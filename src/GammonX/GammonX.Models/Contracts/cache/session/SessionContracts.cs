using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// One immutable fragment of a game's history, linked in chronological order.
/// </summary>
/// <param name="Events">History entries in play order.</param>
/// <param name="Next">Address of the next fragment or null.</param>
public sealed record GameHistoryChunk(BoardEvent[] Events, string? Next)
{
    /// <summary>Maximum number of events per independently transferable fragment.</summary>
    public const int MaxEvents = 1024;

    /// <summary>Returns the content address for the serialized fragment.</summary>
    /// <returns>SHA-256 address.</returns>
    public string Address()
    {
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, JsonSerializerOptions.Web)));
    }
}

/// <summary>Request to the match session repository.</summary>
/// <param name="Id">Match, participant or publication identifier, or the cursor when listing publications.</param>
/// <param name="Revision">Expected head revision for a mutation, or an immutable revision to read. Zero represents an absent head for mutations and the current head for reads.</param>
/// <param name="State">Match and game state payloads, with external history references.</param>
/// <param name="Hash">Address of the requested history fragment.</param>
/// <param name="History">History fragment to stage.</param>
/// <param name="RequestId">Stable identity of a session mutation or the receipt to read.</param>
/// <param name="UnstartedOnly">Whether removal must target a lobby that has yet to start.</param>
/// <param name="ExpiredAtUtc">Optional inclusive expiry cutoff for pre-start abandonment.</param>
/// <param name="Presence">Connection change for the participant whose deadlines need to pause or resume.</param>
/// <param name="Deadline">Registration generation for warnings and expiries. Expiry claims and timeout mutations also carry the expiry claim ID.</param>
/// <param name="DueThrough">Optional inclusive cutoff for due work, bounded by repository UTC time. Continue with the returned cutoff.</param>
/// <param name="Cursor">Opaque continuation token for the same due-work query.</param>
/// <param name="WarningClaim">Warning delivery attempt and recipient connection generation.</param>
public sealed record DistSessionCommand(
    Guid Id = default,
    long Revision = 0,
    [property: JsonConverter(typeof(SessionPayloadConverter<SessionState>))] SessionState? State = null,
    string? Hash = null,
    [property: JsonConverter(typeof(SessionPayloadConverter<GameHistoryChunk>))] GameHistoryChunk? History = null,
    Guid RequestId = default,
    bool UnstartedOnly = false,
    DateTime? ExpiredAtUtc = null,
    SessionPresenceChange? Presence = null,
    SessionDeadlineFence? Deadline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DueThrough = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Cursor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SessionWarningClaim? WarningClaim = null);

/// <summary>
/// Records pending publication work when a game round or the entire match ends.
/// </summary>
/// <remarks>
/// The result is stored in the same transaction as the session revision that produced it.
/// A worker reads that immutable revision to build the historical records and acknowledges the result after sending all required records.
/// If publication is interrupted, a later attempt can rebuild the same records from the revision and reuse their game and match identifiers.
/// </remarks>
/// <param name="Id">Stable result identifier used for acknowledgment. It is the request ID of the commit that produced the result.</param>
/// <param name="MatchId">Identifier of the match whose session contains the result.</param>
/// <param name="Revision">Immutable session revision containing the completed state.</param>
/// <param name="GameRound">One-based round number of a newly completed game, or zero when only the match needs publishing.</param>
/// <param name="MatchEnded">Whether the worker also publishes the completed match, player statistics and applicable rating updates.</param>
public sealed record TerminalSessionResult(Guid Id, Guid MatchId, long Revision, int GameRound, bool MatchEnded);

/// <summary>Result of a match session cache operation.</summary>
/// <param name="Outcome">Result of the cache operation.</param>
/// <param name="Revision">Committed revision.</param>
/// <param name="State">Committed match and game state.</param>
/// <param name="History">Requested game history fragment.</param>
/// <param name="MatchId">Participant lookup result.</param>
/// <param name="Count">Number of active sessions.</param>
/// <param name="Publications">Completed game or match results awaiting publication.</param>
/// <param name="Next">Cursor for the next page of results.</param>
/// <param name="Deadlines">Current deadlines for a match or a page of due registrations.</param>
/// <param name="Cursor">Opaque continuation token for the next page of due work.</param>
/// <param name="WarningClaimUntil">UTC instant when the warning delivery claim expires.</param>
/// <param name="AsOf">Repository UTC cutoff for a due page, or the UTC time used to grant a warning claim.</param>
/// <param name="Attempt">One-based publication attempt granted by a result claim.</param>
public sealed record DistSessionResult(
    CacheOperationOutcome Outcome,
    long Revision = 0,
    [property: JsonConverter(typeof(SessionPayloadConverter<SessionState>))] SessionState? State = null,
    [property: JsonConverter(typeof(SessionPayloadConverter<GameHistoryChunk>))] GameHistoryChunk? History = null,
    Guid? MatchId = null,
    int Count = 0,
    TerminalSessionResult[]? Publications = null,
    Guid? Next = null,
    SessionTurnDeadline[]? Deadlines = null,
    string? Cursor = null,
    DateTimeOffset? WarningClaimUntil = null,
    DateTimeOffset? AsOf = null,
    int? Attempt = null)
    : DistResultBase(Outcome);
