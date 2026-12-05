namespace GammonX.Server.Services
{
    /// <summary>
    /// Configures the expired lobby cleanup pass of <see cref="LobbyCleanupService"/>.
    /// </summary>
    public sealed class LobbyCleanupOptions
    {
        /// <summary>
        /// Gets the default time budget of one cleanup pass, sized for the in-memory LOCAL provider.
        /// </summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Gets the time budget of one cleanup pass. Lobbies not cleaned up within the budget are retried on the next pass.
        /// </summary>
        public TimeSpan Timeout { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="LobbyCleanupOptions"/> class.
        /// </summary>
        /// <param name="timeout">The time budget of one cleanup pass. Must be positive.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="timeout"/> is not positive.</exception>
        public LobbyCleanupOptions(TimeSpan timeout)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
            Timeout = timeout;
        }
    }
}
