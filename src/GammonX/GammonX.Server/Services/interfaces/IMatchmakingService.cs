using GammonX.Server.Models;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Provides the capability to join players into a match lobby.
    /// Goals of this concurrency robust matchmaking service:
	/// - No player is matched twice
	/// - No player disappears
	/// - All matches are valid
	/// - Thread interleavings do not corrupt state
	/// Key idea is to run <see cref="MatchQueuedPlayersAsync"/> in parallel from multiple threads against the same queues.
	/// </summary>
	public interface IMatchmakingService
	{
        /// <summary>
		/// Gets the number of published lobbies.
		/// </summary>
        int LobbyCount { get; }

        /// <summary>
		/// Reads a players pending ticket, optionally renewing its polling deadline.
		/// </summary>
		/// <param name="playerId">The player id to find.</param>
		/// <param name="queueId">The queue id to find.</param>
		/// <param name="renew">If true, the pending entry's last seen timestamp is updated to the current time.</param>
		/// <returns>The pending queue entry, or null if not found.</returns>
        ValueTask<QueueEntry?> FindPendingAsync(Guid playerId, Guid queueId, bool renew);

        /// <summary>
		/// Finds the current match for a participant using their ticket or match ID.
		/// </summary>
		/// <param name="playerId">The player id to find.</param>
		/// <param name="ticketOrMatchId">The queue entry or match id to find.</param>
		/// <returns>The match id, or null if not found.</returns>
        ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId);

        /// <summary>
		/// Looks up a pre-start lobby by its match ID or a participants ticket.
		/// </summary>
		/// <param name="matchOrTicketId">The match id or queue entry id to find.</param>
		/// <returns>The match lobby, or null if not found.</returns>
        ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId);

        /// <summary>
		/// Retires the pre-start lobby while retaining active participation
		/// .</summary>
		/// <param name="matchId">The match id to retire.</param>
		/// <returns>True if the lobby was removed. False if it was already removed
        ValueTask<bool> RemoveLobbyAsync(Guid matchId);

        /// <summary>
		/// Returns the IDs of lobbies whose start deadline has elapsed.
		/// </summary>
		/// <param name="utcNow">The current UTC time.</param>
		/// <param name="cancellationToken">The cancellation token.</param>
		/// <returns>An array of expired match IDs.</returns>
        ValueTask<Guid[]> FindExpiredLobbiesAsync(DateTime utcNow, CancellationToken cancellationToken);

        /// <summary>
		/// Discards pending tickets that have exceeded the polling timeout.
		/// </summary>
		/// <param name="timeout">The polling timeout.</param>
        ValueTask ExpireTicketsAsync(TimeSpan timeout);

        /// <summary>
		/// Checks for another pending ticket or lobby before removing a live connection.
		/// </summary>
		/// <param name="playerId">The player id to check.</param>
		/// <returns>True if the player has another pending ticket or lobby. False otherwise.</returns>
        ValueTask<bool> HasPendingParticipationAsync(Guid playerId);

        /// <summary>
		/// Releases a participation only if it still belongs to this match.
		/// </summary>
		/// <param name="playerId">The player id to release.</param>
		/// <param name="matchId">The match id to release.</param>
        ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId);

		/// <summary>
		/// Tries to find a queue entry by its id. Returns null if not found.
		/// </summary>
		/// <param name="queueId">Queue id to find.</param>
		/// <param name="entry">Result</param>
		/// <returns>Boolean indicating if a queue entry was found.</returns>
		bool TryFindQueueEntry(Guid queueId, out QueueEntry? entry);

		/// <summary>
		/// Tries to find a match lobby by its match ID or either player's queue-entry ID. Returns null if not found.
		/// </summary>
		/// <param name="matchOrQueueId">Match id/Queue id to search for.</param>
		/// <param name="matchLobby">Result.</param>
		/// <returns>Boolean indicating if a match lobby was found.</returns>
		bool TryFindMatchLobby(Guid matchOrQueueId, out MatchLobby? matchLobby);

		/// <summary>
		/// Removes a match lobby with the given <paramref name="matchId"/>.
		/// </summary>
		/// <param name="matchId">Id of the match lobby.</param>
		/// <returns>Returns <c>true</c> if the match lobby was removed. Otherwise returns <c>false</c>.</returns>
		bool TryRemoveMatchLobby(Guid matchId);

		/// <summary>
		/// Joins the given <paramref name="playerId"/> to the matchmaking queue.
		/// </summary>
		/// <param name="playerId">Player to join the queue.</param>
		/// <param name="queueKey">Key of the joined queue.</param>
		/// <returns>A guid of the created match lobby.</returns>
		Task<QueueEntry> JoinQueueAsync(Guid playerId, QueueKey queueKey);

        /// <summary>
        /// The given <paramref name="entry"/> leaves the matchmaking queue.
        /// </summary>
        /// <param name="entry">Queue entry who wants to leave.</param>
        /// <returns>True if the pending entry was removed. False if it was already matched or removed.</returns>
        Task<bool> LeaveQueueAsync(QueueEntry entry);

        /// <summary>
        /// Updates the <see cref="QueueEntry.LastSeenUtc"/> time stamp to the current time in utc.
        /// </summary>
        void TouchQueueEntry(Guid queueId);

        /// <summary>
        /// Cleans up expired queue entries which have not been polled within the given <paramref name="timeout"/>.
        /// </summary>
        /// <param name="timeout">Timeout after which a queue entry is considered expired.</param>
        void CleanupExpiredQueueEntries(TimeSpan timeout);

        /// <summary>
        /// Checks if some of the players in the queue can be matched together into a match lobby.
        /// </summary>
        /// <returns>A task to be awaited.</returns>
        Task MatchQueuedPlayersAsync();

		/// <summary>
		/// Gets all match lobbies, with one entry per match ID.
		/// </summary>
		/// <returns>Returns an array of distinct match lobbies.</returns>
		MatchLobby[] GetMatchLobbies();

		/// <summary>
		/// Gets all queue entries.
		/// </summary>
		/// <returns>Returns an array of all queue entries.</returns>
		QueueEntry[] GetQueueEntries();
    }
}
