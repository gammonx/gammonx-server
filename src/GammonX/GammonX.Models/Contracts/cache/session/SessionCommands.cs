namespace GammonX.Models.Contracts;

/// <summary>
/// Wire identifiers for the distributed match session API. POST commands to <c>/session/{operation}</c>
/// with a <see cref="DistSessionCommand" /> to receive a <see cref="DistSessionResult" />.
/// </summary>
/// <remarks>
/// Session mutations compare the expected revision with the current head. Each successful mutation records a receipt for its request ID.
/// Reuse the request ID and the original arguments when retrying a mutation.
/// </remarks>
/// <example>
/// <para>
/// To save a move, call <see cref="Read" /> to load the current state. If it returns revision 4, stage any new history fragments with
/// <see cref="WriteHistory" /> and send the updated state to <see cref="Commit" /> with expected revision 4 and a new request ID.
/// A successful commit advances the session to revision 5.
/// If the response is lost, retry the same commit or use <see cref="ReadMutation" /> with the match ID and request ID to check its receipt.
/// </para>
/// <para>
/// If that move ends a game or match, a publisher finds its result through <see cref="Results" />, claims it with <see cref="ClaimResult" />
/// and calls <see cref="Read" /> with the result's exact revision. It calls <see cref="AcknowledgeResult" /> after sending the required
/// history, statistics and rating work, or after giving up on a result that keeps failing.
/// </para>
/// </example>
public static class SessionCommands
{
    /// <summary>
    /// Reads the current live session when <see cref="DistSessionCommand.Revision" /> is zero, or the named immutable revision otherwise.
    /// Use <see cref="ReadHistory" /> to resolve history references from the returned state.
    /// </summary>
    public const string Read = "read";

    /// <summary>
    /// Writes a new session revision when the expected revision and lifecycle state match. Use revision zero to create a session from its lobby.
    /// Starting play retires the lobby and retains the players' reservations. Ending the match retires the session and releases those reservations.
    /// A commit that finishes a game or match also records a <see cref="TerminalSessionResult" />.
    /// </summary>
    public const string Commit = "commit";

    /// <summary>
    /// Abandons a session or lobby at the expected revision and releases its reservations. Set <see cref="DistSessionCommand.UnstartedOnly" />
    /// to require a waiting lobby and <see cref="DistSessionCommand.ExpiredAtUtc" /> to require that its start deadline has passed.
    /// </summary>
    public const string Remove = "remove";

    /// <summary>
    /// Looks up the committed revision for a mutation by match ID and <see cref="DistSessionCommand.RequestId" />.
    /// </summary>
    public const string ReadMutation = "read-mutation";

    /// <summary>Reads the current registrations for a match by match ID.</summary>
    public const string ReadDeadlines = "read-deadlines";

    /// <summary>Updates a participant's connection generation and reconciles the match's deadlines in the same transaction.</summary>
    public const string UpdatePresence = "update-presence";

    /// <summary>Pages through registrations that may need warning delivery or timeout processing by the requested cutoff.</summary>
    public const string DueDeadlines = "due-deadlines";

    /// <summary>Claims an expired registration before loading its match and returns the current deadlines for that match.</summary>
    public const string ClaimExpiry = "claim-expiry";

    /// <summary>Releases an unresolved expiry claim so the registration is due again for the next worker scan.</summary>
    public const string ReleaseExpiry = "release-expiry";

    /// <summary>Claims a due warning for its current recipient for a bounded interval.</summary>
    public const string ClaimWarning = "claim-warning";

    /// <summary>Acknowledges a claimed warning and advances its next due time to expiry.</summary>
    public const string RecordWarning = "record-warning";

    /// <summary>
    /// Lists pending <see cref="TerminalSessionResult" /> records. Set <see cref="DistSessionCommand.Id" /> to <see cref="System.Guid.Empty" />
    /// on the first request and copy <see cref="DistSessionResult.Next" /> into the same field to continue paging.
    /// </summary>
    public const string Results = "results";

    /// <summary>
    /// Claims a pending result by <see cref="TerminalSessionResult.Id" /> for one publication attempt and returns the attempt number in
    /// <see cref="DistSessionResult.Attempt" />. Another worker can claim the result again once the claim lapses after one minute.
    /// </summary>
    public const string ClaimResult = "claim-result";

    /// <summary>
    /// Removes a pending result by <see cref="TerminalSessionResult.Id" /> after all required work has been sent.
    /// </summary>
    public const string AcknowledgeResult = "acknowledge-result";

    /// <summary>
    /// Returns the live match ID for a human participant, including after the lobby has been retired. Use <see cref="Read" /> to load the state.
    /// </summary>
    public const string Player = "player";

    /// <summary>
    /// Returns the number of live session records, including sessions waiting to start.
    /// </summary>
    public const string Count = "count";

    /// <summary>
    /// Stages an immutable <see cref="GameHistoryChunk" /> under its content hash. Stage a fragment's successor first so
    /// that <see cref="Commit" /> can reference a complete chain. Returns a conflict unless the match has a live session or a
    /// lobby whose first session commit is still pending.
    /// </summary>
    public const string WriteHistory = "write-history";

    /// <summary>
    /// Loads a game history fragment by match ID and hash. Follow <see cref="GameHistoryChunk.Next" /> to continue in play order.
    /// </summary>
    public const string ReadHistory = "read-history";

    /// <summary>Gets the command identifiers registered by the session API.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly([
        Read,
        Commit,
        Remove,
        ReadMutation,
        ReadDeadlines,
        UpdatePresence,
        DueDeadlines,
        ClaimExpiry,
        ReleaseExpiry,
        ClaimWarning,
        RecordWarning,
        Results,
        ClaimResult,
        AcknowledgeResult,
        Player,
        Count,
        WriteHistory,
        ReadHistory]);
}
