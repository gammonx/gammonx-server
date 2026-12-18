namespace GammonX.Server
{
	public class BotServiceOptions
	{
		/// <summary>
		/// Gets or sets the base url of the wildbg bot service.
		/// </summary>
		public string WILDBG { get; set; } = string.Empty;

		/// <summary>
		/// Gets or sets the base url of the mars bot service.
		/// </summary>
		public string MARS { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the timeout in seconds
        /// </summary>
        public int TIMEOUT_SECONDS { get; set; } = 10;

        /// <summary>
        /// Gets or sets the total number of Mars request attempts, including the initial attempt.
        /// Defaults to one to avoid repeating expensive evaluations after a timeout.
        /// </summary>
		public int MAX_RETRY_ATTEMPTS { get; set; } = 1;

        /// <summary>
        /// Gets or sets the timeout in seconds of a Mars match analysis; it is separate from <see cref="TIMEOUT_SECONDS"/>
        /// because an analysis grades every decision of a match.
        /// </summary>
        public int ANALYSIS_TIMEOUT_SECONDS { get; set; } = 120;

        public int RETRY_BASE_DELAY_MILLISECONDS { get; set; } = 1000;
	}
}
