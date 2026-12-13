namespace GammonX.DynamoDb.Items
{
	internal static class ItemTypes
	{
		#region Storage Items

		public const string PlayerItemType = "Player";

		public const string PlayerRatingItemType = "PlayerRating";

		public const string RatingPeriodItemType = "RatingPeriod";

        public const string PlayerStatsItemType = "PlayerStats";

		public const string MatchItemType = "Match";

		public const string MatchHistoryItemType = "MatchHistory";

		public const string GameItemType = "Game";

		public const string GameHistoryItemType = "GameHistory";

		#endregion Storage Items

		#region Cache Items

		public const string MatchLobbyItemType = "MatchLobby";

		public const string MatchSessionHeadItemType = "MatchSessionHead";

		public const string MatchSessionRevisionItemType = "MatchSessionRevision";

		public const string PlayerParticipationItemType = "PlayerParticipation";

		public const string QueueTicketItemType = "QueueTicket";

		public const string TurnRegistrationItemType = "TurnRegistration";

		public const string LobbyReceiptItemType = "LobbyReceipt";

		public const string SessionPageItemType = "SnapshotPage";

		public const string MatchAnalysisItemType = "MatchAnalysis";

		#endregion Cache Items
	}
}
