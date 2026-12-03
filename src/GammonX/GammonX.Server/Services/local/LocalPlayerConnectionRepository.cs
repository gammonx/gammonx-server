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
            var candidate = new Lazy<PlayerConnection>(() => new PlayerConnection(playerId, connectionId));

            while (true)
            {
                var entry = _connections.GetOrAdd(playerId, candidate);

                lock (entry)
                {
                    if (!_connections.TryGetValue(playerId, out var current) || !ReferenceEquals(current, entry))
                    {
                        continue;
                    }

                    entry.Value.SetConnectionId(connectionId);
                    entry.Value.LastSeenUtc = DateTime.UtcNow;

                    return entry;
                }
            }
        }

        /// <inheritdoc />
        public bool TryRemove(Guid playerId)
        {
            return _connections.TryRemove(playerId, out var _);
        }

        /// <inheritdoc />
        public bool TryRemove(Guid playerId, string? connectionId)
        {
            if (!_connections.TryGetValue(playerId, out var entry))
            {
                return false;
            }

            lock (entry)
            {
                return string.Equals(entry.Value.ConnectionId, connectionId, StringComparison.Ordinal) &&
                    _connections.TryRemove(new KeyValuePair<Guid, Lazy<PlayerConnection>>(playerId, entry));
            }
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
