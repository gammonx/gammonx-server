using GammonX.Models.Enums;
using GammonX.Models.Helpers;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Models
{
    /// <summary>
    /// REST Join request for a match lobby.
    /// </summary>
    /// <param name="PlayerId">Player who joins the matchmaking process.</param>
    /// <param name="MatchVariant">Match queue to join.</param>
    /// <param name="MatchModus">Match modus to join.</param>
    /// <param name="MatchType">Match type to play.</param>
    /// <param name="BotLevel">Bot level to play against. Only relevant for bot queues, null and ignored otherwise.</param>
    public record JoinRequest(Guid PlayerId, MatchVariant MatchVariant, MatchModus MatchModus, MatchType MatchType, BotLevel? BotLevel = null);

	/// <summary>
	/// REST Status match lobby request.
	/// </summary>
	/// <param name="PlayerId">Player who requests the match lobby status.</param>
	/// <param name="MatchModus">Match modus which determines the queue type.</param>
	public record StatusRequest(Guid PlayerId, MatchModus MatchModus);

    /// <summary>
    /// Unique key of a variant, modus and type specific machtmaking queue.
    /// </summary>
    /// <param name="MatchVariant">Match variant.</param>
    /// <param name="MatchModus">Match type.</param>
    /// <param name="MatchType">Match type to play.</param>
    /// <param name="BotLevel">Bot opponents level, including server-selected ranked opponents. Unknown for player opponents.</param>
    public record QueueKey(MatchVariant MatchVariant, MatchModus MatchModus, MatchType MatchType, BotLevel BotLevel = BotLevel.Unknown);

    /// <summary>
    /// Internal ticket for a player in the matchmaking queue.
    /// </summary>
    public sealed class LobbyTicket
    {
        /// <summary>
        /// Captures an immediate bot assignment even if the caller retries after retirement.
        /// </summary>
        internal Guid? AssignedMatchId { get; set; }

        // volatile-like semantics via Interlocked
        private long _lastSeenTicks;

        /// <summary>
        /// Gets the id of the ticket.
        /// </summary>
        public Guid Id { get; }

        /// <summary>
        /// Gets the player id of the enqueued player.
        /// </summary>
        public Guid PlayerId { get; }

        /// <summary>
        /// Gets the queue key defining the variant, mode and type of the ticket.
        /// </summary>
        public QueueKey QueueKey { get; }

        /// <summary>
        /// Gets the date time in utc when the entry was enqueued.
        /// </summary>
        public DateTime EnqueuedAtUtc
        {
            get;
            internal set => field = DateTimeHelper.RequireUtc(value, nameof(EnqueuedAtUtc));
        }

        /// <summary>
        /// Gets the current ranked rating of the player for the given variant.
        /// Only relevant for ranked queues. In other cases, this value is 0.
        /// </summary>
        // ReSharper disable once RedundantDefaultMemberInitializer
        public double CurrentRating { get; } = 0;

        /// <summary>
        /// Gets the date time in utc when the entry was last seen (polled by the client).
        /// If the last seen time is too old, the entry can be considered stale and removed from the queue.
        /// </summary>
        public DateTime LastSeenUtc
        {
            get => new(Interlocked.Read(ref _lastSeenTicks), DateTimeKind.Utc);
            set => Interlocked.Exchange(ref _lastSeenTicks, DateTimeHelper.RequireUtc(value, nameof(LastSeenUtc)).Ticks);
        }

        /// <summary>
        /// Creates a new ticket.
        /// </summary>
        /// <param name="id">Id of the ticket.</param>
        /// <param name="playerId">Player of the ticket.</param>
        /// <param name="queueKey">Constructed key of the ticket.</param>
        /// <param name="enqueuedAtUtc">Time of enqueuing.</param>
        /// <param name="currentRating">Ranked rating for the given variant.</param>
        public LobbyTicket(Guid id, Guid playerId, QueueKey queueKey, DateTime enqueuedAtUtc, double currentRating)
        {
            Id = id;
            PlayerId = playerId;
            QueueKey = queueKey;
            EnqueuedAtUtc = enqueuedAtUtc;
            CurrentRating = currentRating;
            LastSeenUtc = DateTime.UtcNow;
        }
    }
}
