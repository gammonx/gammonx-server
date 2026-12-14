using GammonX.Models.Contracts;

using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Server.Contracts
{
	[DataContract]
	public sealed class EventMatchStatePayload : MatchStatePayload
	{
		/// <summary>
		/// Gets or sets the relative API URL of this match's rating change.
		/// </summary>
        /// <remarks>
        /// Present for Ranked match-end events. The endpoint reads stored data; the client can retry
        /// after a delay while PreviousRating and RatingChange are null because processing is pending.
        /// RatingChange belongs to this match only (post-match minus pre-match rating), also after later matches.
        /// </remarks>
        [DataMember(Name = "ratingUrl", IsRequired = false, EmitDefaultValue = false)]
        public string? RatingUrl { get; set; }

        /// <summary>
        /// Gets or sets the URL, relative to the game service base, to poll for the completed game's
        /// summary or the completed match's analysis.
        /// </summary>
        [DataMember(Name = "analysisUrl", IsRequired = false, EmitDefaultValue = false)]
        public string? AnalysisUrl { get; set; }

		/// <summary>
		/// Appends the rating change URL for this player when a Ranked match ends.
		/// </summary>
		/// <param name="playerId">Player whose rating change of this match is requested.</param>
		/// <param name="serverEventType">Match state payload type.</param>
		public void AppendRatingUrl(Guid playerId, string serverEventType)
		{
			if (serverEventType.Equals(ServerEventTypes.MatchEndedEvent) && Modus == MatchModus.Ranked)
			{
				// This match's stored period supplies the pre- and post-match ratings; the request does not update ratings.
				RatingUrl = $"players/{playerId}/rating/{Variant}/{Type}?matchId={Id}";
			}
		}
    }
}
