namespace GammonX.Models.Contracts;

/// <summary>
/// Wire identifiers for distributed matchmaking. POST commands to <c>/lobby/{operation}</c>
/// with a <see cref="DistLobbyCommand" /> to receive a <see cref="DistLobbyResult" />.
/// </summary>
/// <remarks>
/// The game server supplies the verified player ID in <c>X-GammonX-Player</c> for <see cref="Join" />, <see cref="Resume" />,
/// <see cref="Status" /> and <see cref="Cancel" />. Admission, cancellation, pairing and cleanup commands reuse the same
/// <see cref="DistLobbyCommand.RequestId" /> across retries. Status renewal reuses the same <see cref="DistLobbyCommand.RenewAt" />.
/// </remarks>
/// <example>
/// <para>
/// Two players call <see cref="Join" /> for the same queue and receive separate tickets. The matchmaking worker finds those tickets through
/// <see cref="Candidates" /> and passes them in <see cref="DistLobbyCommand.Id" /> and <see cref="DistLobbyCommand.OtherId" /> to <see cref="Pair" />.
/// Each player's next <see cref="Status" /> returns the same match ID, which the server passes to <see cref="Lobby" /> to read the participants and rules.
/// </para>
/// <para>
/// When play starts, <see cref="SessionCommands.Commit" /> retires the lobby and retains the players' reservations through the match.
/// The cleanup worker can use <see cref="Lobbies" /> to find expired lobbies and pass them to the session API for abandonment.
/// </para>
/// </example>
public static class LobbyCommands
{
    /// <summary>
    /// Reserves a player and creates a ticket for the requested queue, or returns their existing admission for that queue.
    /// A direct bot join also creates the lobby and returns its match ID in the ticket.
    /// </summary>
    public const string Join = "join";

    /// <summary>
    /// Returns the player's existing live or matched ticket for the requested queue. When no admission exists,
    /// returns <see cref="CacheOperationOutcome.Missing" /> so the caller can use <see cref="Join" />.
    /// </summary>
    public const string Resume = "resume";

    /// <summary>
    /// Looks up a ticket or match assignment owned by the player. A request with <see cref="DistLobbyCommand.Renew" /> and a newer
    /// <see cref="DistLobbyCommand.RenewAt" /> renews a live pending ticket.
    /// </summary>
    public const string Status = "status";

    /// <summary>
    /// Cancels a live pending ticket owned by the player and releases its reservation. If pairing has already succeeded, returns the assignment.
    /// </summary>
    public const string Cancel = "cancel";

    /// <summary>
    /// Removes a pending ticket whose inactivity deadline has passed and releases its reservation.
    /// </summary>
    public const string Expire = "expire";

    /// <summary>
    /// Claims eligible pending tickets and creates a lobby in the same transaction as the ticket and reservation updates.
    /// Supply two ticket IDs for a player pairing, or one ranked ticket and a bot difficulty for ranked bot pairing.
    /// The request ID becomes the new lobby's match ID.
    /// </summary>
    public const string Pair = "pair";

    /// <summary>
    /// Looks up a published pre-start lobby by match ID or by a ticket assigned to that match.
    /// </summary>
    public const string Lobby = "lobby";

    /// <summary>
    /// Removes a pre-start lobby that has no session record. Set <see cref="DistLobbyCommand.Release" /> to release its human reservations
    /// and <see cref="DistLobbyCommand.Until" /> to require an expired lobby at the supplied cutoff.
    /// Use <see cref="SessionCommands.Remove" /> to abandon a lobby with session state atomically.
    /// </summary>
    public const string Retire = "retire";

    /// <summary>
    /// Checks whether a player has a live pending ticket or a reservation for a published pre-start lobby.
    /// Use <see cref="SessionCommands.Player" /> to look up a live session.
    /// </summary>
    public const string Participation = "participation";

    /// <summary>
    /// Releases a player's reservation only when <see cref="DistLobbyCommand.OtherId" /> matches its current pending ticket or assigned match.
    /// The session API releases reservations for matches with session records as part of session retirement.
    /// </summary>
    public const string Release = "release";

    /// <summary>
    /// Lists pending tickets of every queue of the normal or ranked <see cref="DistLobbyCommand.Mode" />, queue by queue and each queue
    /// in enqueue order. Copy <see cref="DistLobbyResult.Cursor" /> into the next request for the same mode.
    /// <see cref="Pair" /> rechecks the tickets before claiming them.
    /// </summary>
    public const string Candidates = "candidates";

    /// <summary>
    /// Lists pre-start lobbies ordered by start deadline through the inclusive <see cref="DistLobbyCommand.Until" /> cutoff.
    /// Copy <see cref="DistLobbyResult.Cursor" /> into the next request with the same cutoff.
    /// </summary>
    public const string Lobbies = "lobbies";

    /// <summary>
    /// Gets all command identifiers exposed by the lobby API.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
        [Join, Resume, Status, Cancel, Expire, Pair, Lobby, Retire, Participation, Release, Candidates, Lobbies]);
}
