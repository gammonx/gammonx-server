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
		/// The queue ID with <see cref="TicketStatus.WaitingForOpponent"/>. A paired ticket also reports its queue ID: clients
		/// resolve the match through the next status poll.
		/// </returns>
		public static RequestTicketPayload ToPayload(this LobbyTicket ticket)
		{
			return new RequestTicketPayload { QueueId = ticket.Id, MatchId = null, Status = TicketStatus.WaitingForOpponent };
		}
	}
}
