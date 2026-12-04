using GammonX.Server.Contracts;

using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Owns an isolated working snapshot. Disposing discards uncommitted changes.
/// </summary>
public interface IMatchSessionLease : IAsyncDisposable
{
    /// <summary>
    /// Reads the working snapshot, if the match exists.
    /// </summary>
    IMatchSessionModel? Get();

    /// <summary>
    /// Reads the working snapshot or creates the session.
    /// </summary>
    /// <param name="queueKey">The queue key for the session.</param>
    /// <returns>A task representing the asynchronous operation, with the match session model.</returns>
    ValueTask<IMatchSessionModel> GetOrCreateAsync(QueueKey queueKey);

    /// <summary>
    /// Publishes the working snapshot if the lease still represents the current session revision.
    /// </summary>
    /// <returns>A task representing the asynchronous operation, with a boolean indicating success.</returns>
    ValueTask<bool> TryCommitAsync();

    /// <summary>
    /// Publishes the working snapshot if the lease still represents the current session revision.
    /// </summary>
    /// <remarks>Throws an exception if the session has been modified by another client.</remarks>
    /// <returns>A task representing the asynchronous operation.</returns>
    ValueTask CommitAsync();

    /// <summary>
    /// Removes the session and discards any working snapshot.
    /// </summary>
    /// <returns>A task representing the asynchronous operation, with a boolean indicating success.</returns>
    ValueTask<bool> TryRemoveAsync();

    /// <summary>
    /// Checks whether this match has started.
    /// </summary>
    /// <returns>True if the match has started, false otherwise.</returns>
    bool HasStarted();

    /// <summary>
    /// Resolves a seated player's current connection to their ID.
    /// </summary>
    /// <param name="connectionId">The connection ID to resolve.</param>
    /// <returns>The ID of the seated player using the connection.</returns>
    /// <exception cref="InvalidOperationException">No match is loaded, or no seated player uses the connection.</exception>
    Guid GetCallingPlayerId(string connectionId);

    /// <summary>
    /// Gets the caller's opponent.
    /// </summary>
    /// <param name="callingPlayerId">The calling player's ID.</param>
    /// <returns>The opponent's player ID.</returns>
    Guid GetOtherPlayerId(Guid callingPlayerId);

    /// <summary>
    /// Checks whether a player occupies a bot seat.
    /// </summary>
    /// <param name="playerId">The player ID to check.</param>
    /// <returns>True if the player is a bot, false otherwise.</returns>
    bool IsBotPlayer(Guid playerId);

    /// <summary>
    /// Gets a seated player's current connection.
    /// </summary>
    /// <param name="playerId">The player ID to find.</param>
    /// <returns>The connection ID of the seated player.</returns>
    /// <exception cref="InvalidOperationException">No match is loaded, or the player is not seated in it.</exception>
    string GetPlayerConnectionId(Guid playerId);

    /// <summary>
    /// Checks whether the caller plays white.
    /// </summary>
    /// <param name="callingPlayerId">The calling player's ID.</param>
    /// <returns>True if the caller plays white, false otherwise.</returns>
    bool IsWhite(Guid callingPlayerId);

    /// <summary>
    /// Builds a detached game response for the caller.
    /// </summary>
    /// <param name="callingPlayerId">The calling player's ID.</param>
    /// <returns>The game state payload, or null if not found.</returns>
    EventGameStatePayload? ReadGameState(Guid callingPlayerId);

    /// <summary>
    /// Builds a detached match response for the caller.
    /// </summary>
    /// <param name="callingPlayerId">The calling player's ID.</param>
    /// <returns>The match state payload, or null if not found.</returns>
    EventMatchStatePayload? ReadMatchState(Guid callingPlayerId);
}
