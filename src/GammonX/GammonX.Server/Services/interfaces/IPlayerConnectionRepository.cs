using GammonX.Server.Models;

namespace GammonX.Server.Services;

/// <summary>
/// Resolves live player connections used by the transport.
/// </summary>
public interface IPlayerConnectionRepository
{
    /// <summary>
    /// Looks up the current connection record for a player.
    /// </summary>
    /// <param name="playerId">The player id to find.</param>
    /// <returns>The player connection, or null if not found.</returns>
    PlayerConnection? Get(Guid playerId);

    /// <summary>
    /// Gets the connection record, creating it if necessary.
    /// </summary>
    /// <param name="playerId">The player id to find or create.</param>
    /// <returns>The player connection.</returns>
    PlayerConnection GetOrCreate(Guid playerId);

    /// <summary>
    /// Registers or replaces the current transport connection.
    /// </summary>
    /// <param name="playerId">The player id to register or update.</param>
    /// <param name="connectionId">The connection id.</param>
    /// <returns>A lazy-initialized player connection.</returns>
    Lazy<PlayerConnection> AddOrUpdate(Guid playerId, string connectionId);

    /// <summary>
    /// Removes the player's connection record if present.
    /// </summary>
    /// <param name="playerId">The player id to remove.</param>
    /// <returns>true if the connection was removed; otherwise, false.</returns>
    bool TryRemove(Guid playerId);

    /// <summary>
    /// Removes the player's record if its current socket matches the expected value.
    /// </summary>
    /// <param name="playerId">The player id to remove.</param>
    /// <param name="connectionId">The expected socket id, or null for a record with no socket.</param>
    /// <returns>True if the socket still owned the record and it was removed.</returns>
    bool TryRemove(Guid playerId, string? connectionId);
}
