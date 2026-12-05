using GammonX.Models.Enums;
using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Models.Contracts;

/// <summary>
/// Normalized matchmaking preferences carried by the game service.
/// </summary>
/// <param name="Variant">Rules to play.</param>
/// <param name="Mode">Matchmaking mode.</param>
/// <param name="Type">Match length.</param>
/// <param name="BotLevel">Requested direct bot difficulty, or Unknown for player queues.</param>
public sealed record DistLobbyQueue(
    MatchVariant Variant,
    MatchModus Mode,
    MatchType Type,
    BotLevel BotLevel = BotLevel.Unknown);

/// <summary>
/// A service-authenticated matchmaking operation. The REST path selects the operation.
/// </summary>
/// <param name="Id">Ticket, match or player to look up, depending on the operation.</param>
/// <param name="RequestId">Unique identity retained across retries of a mutation.</param>
/// <param name="Queue">Queue to join or resume.</param>
/// <param name="Mode">Mode filter for participant status or cancellation, or the mode whose queues candidate discovery lists.</param>
/// <param name="OtherId">Second ticket ID for pairing, or the pending ticket or assigned match ID for release.</param>
/// <param name="BotLevel">Difficulty for a ranked bot pairing.</param>
/// <param name="Rating">Historical player rating for a ranked join.</param>
/// <param name="Renew">Whether status should renew a live ticket.</param>
/// <param name="RenewAt">Fixed UTC polling instant shared by all attempts of a renewal.</param>
/// <param name="Release">Whether retiring an unstarted lobby also releases its players.</param>
/// <param name="Until">Inclusive UTC deadline for discovery or conditional lobby expiry.</param>
/// <param name="Cursor">Opaque continuation from the preceding page.</param>
public sealed record DistLobbyCommand(
    Guid Id = default,
    Guid RequestId = default,
    DistLobbyQueue? Queue = null,
    MatchModus Mode = MatchModus.Unknown,
    Guid? OtherId = null,
    BotLevel BotLevel = BotLevel.Unknown,
    double Rating = 0,
    bool Renew = false,
    DateTimeOffset? RenewAt = null,
    bool Release = false,
    DateTimeOffset? Until = null,
    string? Cursor = null);

/// <summary>
/// A player?s queue ticket.
/// </summary>
/// <param name="Id">Original ticket identifier.</param>
/// <param name="PlayerId">Player who owns the ticket.</param>
/// <param name="Queue">Normalized request.</param>
/// <param name="EnqueuedAt">Immutable place in queue order.</param>
/// <param name="LastSeenAt">Last successful renewal.</param>
/// <param name="Rating">Rating at admission.</param>
/// <param name="MatchId">Assigned match, if paired.</param>
public sealed record DistLobbyTicket(
    Guid Id,
    Guid PlayerId,
    DistLobbyQueue Queue,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset LastSeenAt,
    double Rating,
    Guid? MatchId);

/// <summary>
/// A published match waiting for play.
/// </summary>
/// <param name="Id">Match identifier.</param>
/// <param name="First">First player.</param>
/// <param name="Second">Second participant, including a shared bot profile.</param>
/// <param name="Queue">Rules and selected bot difficulty.</param>
/// <param name="ExpiresAt">Original start deadline.</param>
public sealed record DistLobby(
    Guid Id,
    Guid First,
    Guid Second,
    DistLobbyQueue Queue,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Wire result of a lobby command or page query.
/// </summary>
/// <param name="Outcome">Outcome of the lobby command or query.</param>
/// <param name="Ticket">Current or originally committed ticket.</param>
/// <param name="Lobby">Published lobby for a lookup.</param>
/// <param name="Tickets">One ordered page of candidates.</param>
/// <param name="Lobbies">One ordered page of lobbies.</param>
/// <param name="Cursor">Continuation for the same query, or null on the final page.</param>
public record DistLobbyResult(
    CacheOperationOutcome Outcome,
    DistLobbyTicket? Ticket = null,
    DistLobby? Lobby = null,
    DistLobbyTicket[]? Tickets = null,
    DistLobby[]? Lobbies = null,
    string? Cursor = null)
    : DistResultBase(Outcome);
