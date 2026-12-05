namespace GammonX.Server
{
	public class GameServiceOptions
	{
		/// <summary>
		/// Gets or sets the base URL of the game service for the routing.
		/// </summary>
		public string BasePath { get; set; } = string.Empty;

		/// <summary>
		/// Gets or sets the timeout in seconds of a single request to the distributed cache API.
		/// Only used when <c>CACHE_TYPE</c> is <c>DISTRIBUTED</c>.
		/// </summary>
		public int CACHE_TIMEOUT_SECONDS { get; set; } = 5;

		/// <summary>
		/// Gets or sets the total number of attempts for a distributed cache request, including the initial attempt.
		/// Only timeouts, transport errors, throttling and server errors are retried; every request is safe to repeat.
		/// </summary>
		public int CACHE_MAX_RETRY_ATTEMPTS { get; set; } = 3;

		/// <summary>
		/// Gets or sets the base delay in milliseconds before retrying a distributed cache request.
		/// The delay doubles with every further attempt.
		/// </summary>
		public int CACHE_RETRY_BASE_DELAY_MILLISECONDS { get; set; } = 100;

		/// <summary>
		/// Gets or sets the time in seconds without game service activity after which the polling background workers
		/// (matchmaking, turn deadlines and result publication) are parked until the next activity.
		/// Only used when <c>CACHE_TYPE</c> is <c>DISTRIBUTED</c>. Must cover the longest turn deadline plus the disconnect grace period.
		/// </summary>
		public int WORKER_IDLE_TIMEOUT_SECONDS { get; set; } = 600;
	}
}
