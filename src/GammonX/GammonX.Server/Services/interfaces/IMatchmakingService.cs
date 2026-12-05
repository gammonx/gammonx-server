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
		/// Gets the latest count of published lobbies.
		/// </summary>
        int LobbyCount { get; }

        /// <summary>
		/// Reads a players pending ticket, optionally renewing its polling deadline.
		/// </summary>
		/// <param name="playerId">The player id to find.</param>
		/// <param name="queueId">The queue id to find.</param>
		/// <param name="renew">If true, the pending ticket's last seen timestamp is updated to the current time.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>The pending ticket, or null if not found.</returns>
        ValueTask<LobbyTicket?> FindPendingAsync(Guid playerId, Guid queueId, bool renew, CancellationToken cancellationToken = default);

        /// <summary>
		/// Finds the current match for a participant using their ticket or match ID.
		/// </summary>
		/// <param name="playerId">The player id to find.</param>
		/// <param name="ticketOrMatchId">The ticket or match id to find.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>The match id, or null if not found.</returns>
        ValueTask<Guid?> FindParticipantMatchAsync(Guid playerId, Guid ticketOrMatchId, CancellationToken cancellationToken = default);

        /// <summary>
		/// Looks up a pre-start lobby by its match ID or a participants ticket.
		/// </summary>
		/// <param name="matchOrTicketId">The match id or ticket id to find.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>The match lobby, or null if not found.</returns>
        ValueTask<MatchLobby?> FindLobbyAsync(Guid matchOrTicketId, CancellationToken cancellationToken = default);

        /// <summary>
		/// Retires a pre-start lobby and optionally releases its participants.
		/// </summary>
		/// <param name="matchId">The match id to retire.</param>
        /// <param name="expiredAtUtc">Optional UTC cutoff for conditional expiry.</param>
        /// <param name="release">Release the reservations of an abandoned lobby in the same transition.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>True if the lobby was removed. False if it was already removed.</returns>
        ValueTask<bool> RemoveLobbyAsync(Guid matchId, bool release = false, DateTime? expiredAtUtc = null, CancellationToken cancellationToken = default);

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
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>A task that completes after cleanup.</returns>
        ValueTask ExpireTicketsAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

        /// <summary>
		/// Checks for another pending ticket or lobby before removing a live connection.
		/// </summary>
		/// <param name="playerId">The player id to check.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>True if the player has another pending ticket or lobby. False otherwise.</returns>
        ValueTask<bool> HasPendingParticipationAsync(Guid playerId, CancellationToken cancellationToken = default);

        /// <summary>
		/// Releases a participation only if it still belongs to this match.
		/// </summary>
		/// <param name="playerId">The player id to release.</param>
		/// <param name="matchId">The match id to release.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>A task that completes after cleanup.</returns>
        ValueTask ReleaseParticipationAsync(Guid playerId, Guid matchId, CancellationToken cancellationToken = default);

		/// <summary>
		/// Joins the given <paramref name="playerId"/> to the matchmaking queue.
		/// </summary>
		/// <param name="playerId">Player to join the queue.</param>
		/// <param name="queueKey">Key of the joined queue.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>A guid of the created match lobby.</returns>
		Task<LobbyTicket> JoinQueueAsync(Guid playerId, QueueKey queueKey, CancellationToken cancellationToken = default);

        /// <summary>
        /// The given <paramref name="ticket"/> leaves the matchmaking queue.
        /// </summary>
        /// <param name="ticket">Ticket who wants to leave.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>True if the pending ticket was removed. False if it was already matched or removed.</returns>
        Task<bool> LeaveQueueAsync(LobbyTicket ticket, CancellationToken cancellationToken = default);

        /// <summary>
        /// Checks if some of the players in the queue can be matched together into a match lobby.
        /// </summary>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <returns>A task to be awaited.</returns>
        Task MatchQueuedPlayersAsync(CancellationToken cancellationToken = default);

    }
}
