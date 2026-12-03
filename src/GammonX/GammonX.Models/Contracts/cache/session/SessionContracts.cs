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
/// <param name="Id">Match or participant identifier.</param>
/// <param name="Revision">Revision to publish or remove.</param>
/// <param name="State">Match and game state payloads, with external history references.</param>
/// <param name="Hash">Address of the requested history fragment.</param>
/// <param name="History">History fragment to stage.</param>
public sealed record DistSessionCommand(
    Guid Id = default,
    long Revision = 0,
    [property: JsonConverter(typeof(SessionPayloadConverter<SessionState>))] SessionState? State = null,
    string? Hash = null,
    [property: JsonConverter(typeof(SessionPayloadConverter<GameHistoryChunk>))] GameHistoryChunk? History = null);

/// <summary>Result of a match session cache operation.</summary>
/// <param name="Outcome">Result of the cache operation.</param>
/// <param name="Revision">Committed revision.</param>
/// <param name="State">Committed match and game state.</param>
/// <param name="History">Requested game history fragment.</param>
/// <param name="MatchId">Participant lookup result.</param>
/// <param name="Count">Number of active sessions.</param>
public sealed record DistSessionResult(
    CacheOperationOutcome Outcome,
    long Revision = 0,
    [property: JsonConverter(typeof(SessionPayloadConverter<SessionState>))] SessionState? State = null,
    [property: JsonConverter(typeof(SessionPayloadConverter<GameHistoryChunk>))] GameHistoryChunk? History = null,
    Guid? MatchId = null,
    int Count = 0)
    : DistResultBase(Outcome);
