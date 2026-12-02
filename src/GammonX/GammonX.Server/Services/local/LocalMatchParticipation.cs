using GammonX.Server.Models;
using GammonX.Models.Enums;

namespace GammonX.Server.Services;

/// <summary>
/// Coordinates player participation across all in-memory queues.
/// </summary>
internal sealed class LocalMatchParticipation
{
    // Mode dictionaries and reservations change under the same gate during publication.

    internal Lock Gate { get; } = new();

    private readonly Dictionary<Guid, (LobbyTicket Ticket, Guid? MatchId, Action? RemovePending)> _players = new();

    internal LobbyTicket? FindTicket(Guid playerId, QueueKey key)
    {
        lock (Gate)
        {
            if (_players.TryGetValue(playerId, out var current))
            {
                if (current.MatchId == null && DateTime.UtcNow - current.Ticket.LastSeenUtc > GammonX.Models.Contracts.LobbyRules.Inactivity)
                {
                    current.RemovePending?.Invoke();
                    _players.Remove(playerId);
                    return null;
                }
                if (current.Ticket.QueueKey == key)
                {
                    return current.Ticket;
                }

                throw new InvalidOperationException("Player is already participating in another queue or match.");
            }

            return null;
        }
    }

    internal LobbyTicket Join(LobbyTicket ticket, Action publish, Action? removePending = null)
    {
        lock (Gate)
        {
            if (FindTicket(ticket.PlayerId, ticket.QueueKey) is { } existing)
            {
                return existing;
            }

            _players.Add(ticket.PlayerId, (ticket, null, removePending));

            try
            {
                publish();
                return ticket;
            }
            catch
            {
                _players.Remove(ticket.PlayerId);
                throw;
            }
        }
    }

    internal void Match(LobbyTicket ticket, Guid matchId)
    {
        ticket.AssignedMatchId = matchId;
        _players[ticket.PlayerId] = (ticket, matchId, null);
    }

    internal Guid? FindMatch(Guid playerId, Guid ticketOrMatchId, MatchModus mode)
    {
        lock (Gate)
        {
            if (_players.TryGetValue(playerId, out var current) &&
                current.Ticket.QueueKey.MatchModus == mode &&
                (current.Ticket.Id == ticketOrMatchId || current.MatchId == ticketOrMatchId))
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
                (current.MatchId ?? current.Ticket.Id) == participationId)
            {
                current.RemovePending?.Invoke();
                _players.Remove(playerId);
            }
        }
    }
}
