using GammonX.Server.Models;

namespace GammonX.Server.Contracts
{
	public static class PayloadExtensions
	{
		/// <summary>
		/// Creates the client payload for a matchmaking ticket.
		/// </summary>
		/// <param name="ticket">The pending or paired ticket.</param>
		/// <returns>
		/// The assigned match with <see cref="TicketStatus.OpponentFound"/> once the ticket is paired, otherwise the queue ID with
		/// <see cref="TicketStatus.WaitingForOpponent"/>.
		/// </returns>
		public static RequestTicketPayload ToPayload(this LobbyTicket ticket)
		{
			// A repeated join after pairing returns the paired ticket; report its match like a status poll does.
			if (ticket.AssignedMatchId is Guid matchId)
			{
				return new RequestTicketPayload { QueueId = null, MatchId = matchId, Status = TicketStatus.OpponentFound };
			}

			return new RequestTicketPayload { QueueId = ticket.Id, MatchId = null, Status = TicketStatus.WaitingForOpponent };
		}
	}
}
