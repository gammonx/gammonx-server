using GammonX.Server.Models;

using System.Collections.Concurrent;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Tracks the current live connection for each player in this server process.
    /// </summary>
    public sealed class LocalPlayerConnectionRepository : IPlayerConnectionRepository
    {
        private readonly ConcurrentDictionary<Guid, Lazy<PlayerConnection>> _connections = new();

        /// <inheritdoc />
        public PlayerConnection Create(Guid playerId)
        {
            var lazy = new Lazy<PlayerConnection>(() => new PlayerConnection(playerId));

            if (_connections.TryAdd(playerId, lazy))
            {
                return lazy.Value;
            }
            throw new InvalidOperationException("player connection already exists");

        }

        /// <inheritdoc />
        public PlayerConnection? Get(Guid playerId)
        {
            if (_connections.TryGetValue(playerId, out var lazy))
            {
                return lazy.Value;
            }
            else
            {
                return null;
            }
        }

        /// <inheritdoc />
        public PlayerConnection GetOrCreate(Guid playerId)
        {
            var lazy = _connections.GetOrAdd(
                playerId,
                _ => new Lazy<PlayerConnection>(
                    () => new PlayerConnection(playerId),
                    LazyThreadSafetyMode.ExecutionAndPublication));

            return lazy.Value;
        }

        /// <inheritdoc />
        public Lazy<PlayerConnection> AddOrUpdate(Guid playerId, string connectionId)
        {
            return _connections.AddOrUpdate(
                playerId,
                _ => new Lazy<PlayerConnection>(() => new PlayerConnection(playerId, connectionId)),
                (_, existing) =>
                {
                    existing.Value.SetConnectionId(connectionId);
                    existing.Value.LastSeenUtc = DateTime.UtcNow;
                    return existing;
                });
        }

        /// <inheritdoc />
        public bool TryRemove(Guid playerId)
        {
            return _connections.TryRemove(playerId, out var _);
        }

        /// <inheritdoc />
        public void Remove(Guid playerId)
        {
            if (!_connections.TryRemove(playerId, out var _))
            {
                throw new KeyNotFoundException($"No player connection found for playerId: '{playerId}'");
            }
        }
    }
}
