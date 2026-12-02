using GammonX.Server.Models;

namespace GammonX.Server.Contracts
{
	public static class PayloadExtensions
	{
		public static RequestTicketPayload ToPayload(this LobbyTicket ticket)
		{
			return new RequestTicketPayload { QueueId = ticket.Id,  MatchId = null, Status = TicketStatus.WaitingForOpponent };
		}

		public static RequestTicketPayload ToPayload(this MatchLobby lobby)
		{
			return new RequestTicketPayload { QueueId = null, MatchId = lobby.MatchId, Status = TicketStatus.OpponentFound };
		}
	}
}
