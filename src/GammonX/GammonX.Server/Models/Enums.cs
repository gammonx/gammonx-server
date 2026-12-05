namespace GammonX.Server.Models
{
	/// <summary>
	/// Representst the status of a ticket.
	/// </summary>
	public enum TicketStatus
	{
		/// <summary>
		/// The ticket is still in the queue and waits for a match lobby match/creation.
		/// </summary>
		WaitingForOpponent = 0,
		/// <summary>
		/// The ticket left the queue. A match lobby was created and is waiting to be used.
		/// </summary>
		OpponentFound = 1,
		/// <summary>
		/// The ticket left the queue without starting any match lobby.
		/// </summary>
		Discarded = 2
	}
}
