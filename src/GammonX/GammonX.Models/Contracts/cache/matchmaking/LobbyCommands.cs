namespace GammonX.Models.Contracts;

/// <summary>
/// Wire identifiers for distributed lobby commands.
/// </summary>
public static class LobbyCommands
{
    /// <summary>
    /// Admit a player to a queue or return their current ticket.
    /// </summary>
    public const string Join = "join";

    /// <summary>
    /// Look up an existing admission for the requested queue.
    /// </summary>
    public const string Resume = "resume";

    /// <summary>
    /// Read a player's ticket and optionally renew it.
    /// </summary>
    public const string Status = "status";

    /// <summary>
    /// Cancel a player's pending ticket.
    /// </summary>
    public const string Cancel = "cancel";

    /// <summary>
    /// Discard an inactive ticket.
    /// </summary>
    public const string Expire = "expire";

    /// <summary>
    /// Claim pending tickets and publish a lobby.
    /// </summary>
    public const string Pair = "pair";

    /// <summary>
    /// Look up a published lobby.
    /// </summary>
    public const string Lobby = "lobby";

    /// <summary>
    /// Remove a pre-start lobby.
    /// </summary>
    public const string Retire = "retire";

    /// <summary>
    /// Check a player's pending participation.
    /// </summary>
    public const string Participation = "participation";

    /// <summary>
    /// Release a reservation that still matches its ticket or match ID.
    /// </summary>
    public const string Release = "release";

    /// <summary>
    /// Read one page of pending tickets.
    /// </summary>
    public const string Candidates = "candidates";

    /// <summary>
    /// Read one page of lobbies ordered by start deadline.
    /// </summary>
    public const string Lobbies = "lobbies";

    /// <summary>
    /// Gets all command identifiers exposed by the lobby API.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
        [Join, Resume, Status, Cancel, Expire, Pair, Lobby, Retire, Participation, Release, Candidates, Lobbies]);
}
