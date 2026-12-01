using GammonX.Server.Models;
using GammonX.Models.Enums;

namespace GammonX.Server.Services;

/// <summary>
/// Coordinates human participation across all in-memory queues.
/// </summary>
internal sealed class MatchParticipation
{
    // Mode dictionaries and reservations change under the same gate during publication.

    internal Lock Gate { get; } = new();

    private readonly Dictionary<Guid, (QueueEntry Entry, Guid? MatchId)> _players = new();

    internal QueueEntry? FindEntry(Guid playerId, QueueKey key)
    {
        lock (Gate)
        {
            if (_players.TryGetValue(playerId, out var current))
            {
                if (current.Entry.QueueKey == key)
                {
                    return current.Entry;
                }

                throw new InvalidOperationException("Player is already participating in another queue or match.");
            }

            return null;
        }
    }

    internal QueueEntry Join(QueueEntry entry, Action publish)
    {
        lock (Gate)
        {
            if (FindEntry(entry.PlayerId, entry.QueueKey) is { } existing)
            {
                return existing;
            }

            _players.Add(entry.PlayerId, (entry, null));

            try
            {
                publish();
                return entry;
            }
            catch
            {
                _players.Remove(entry.PlayerId);
                throw;
            }
        }
    }

    internal void Match(QueueEntry entry, Guid matchId)
    {
        _players[entry.PlayerId] = (entry, matchId);
    }

    internal Guid? FindMatch(Guid playerId, Guid ticketOrMatchId, MatchModus mode)
    {
        lock (Gate)
        {
            if (_players.TryGetValue(playerId, out var current) &&
                current.Entry.QueueKey.MatchModus == mode &&
                (current.Entry.Id == ticketOrMatchId || current.MatchId == ticketOrMatchId))
            {
                return current.MatchId;
            }

            return null;
        }
    }

    internal void Release(Guid playerId, Guid participationId)
    {
        lock (Gate)
        {
            if (_players.TryGetValue(playerId, out var current) &&
                (current.MatchId ?? current.Entry.Id) == participationId)
            {
                _players.Remove(playerId);
            }
        }
    }
}
