using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items
{
    /// <summary>
    /// Provides the capability to create items of type <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">Item type.</typeparam>
    public interface IItemFactory<T>
	{
		/// <summary>
		/// Gets the logical table where this type is persisted.
		/// </summary>
		DynamoDbTableType TableType => DynamoDbTableType.Storage;

		/// <summary>
		/// Gets the format of the primary key (hash key).
		/// </summary>
		string PKFormat { get; }

		/// <summary>
		/// Gets the format of the secondary key (range key).
		/// </summary>
		string SKFormat { get; }

		/// <summary>
		/// Gets the prefix of the secondary key (range key).
		/// </summary>
		string SKPrefix { get; }

		/// <summary>
		/// Gets the global secondary index primary key format.
		/// </summary>
		string GSI1PKFormat { get; }

		/// <summary>
		/// Gets the global secondary index secondary key format.
		/// </summary>
		string GSI1SKFormat { get; }

		/// <summary>
		/// Gets the global secondary index secondary key prefix.
		/// </summary>
		string GSI1SKPrefix { get; }

		/// <summary>
		/// Create an item of type <typeparamref name="T"/>.
		/// </summary>
		/// <param name="item">Item attributes.</param>
		/// <returns>An item instance of <typeparamref name="T"/>.</returns>
		T CreateItem(Dictionary<string, AttributeValue> item);

		/// <summary>
		/// Creates a keyed attribute value list by the given instance of <typeparamref name="T"/>.
		/// </summary>
		/// <param name="item">Type to create from.</param>
		/// <returns>A keyed attribute value dict.</returns>
		Dictionary<string, AttributeValue> CreateItem(T item);
	}

	public static class ItemFactoryCreator
	{
		/// <summary>
		/// Creates an item factory.
		/// </summary>
		/// <typeparam name="T">Type of the related item type.</typeparam>
		/// <returns>A factory creating <typeparamref name="T"/>.</returns>
		public static IItemFactory<T> Create<T>()
		{
			object factory = typeof(T) switch
			{
				var type when type == typeof(GameItem) => new GameItemFactory(),
				var type when type == typeof(GameHistoryItem) => new GameHistoryItemFactory(),
				var type when type == typeof(MatchItem) => new MatchItemFactory(),
				var type when type == typeof(MatchHistoryItem) => new MatchHistoryItemFactory(),
				var type when type == typeof(PlayerStatsItem) => new PlayerStatsItemFactory(),
				var type when type == typeof(PlayerRatingItem) => new PlayerRatingItemFactory(),
				var type when type == typeof(PlayerItem) => new PlayerItemFactory(),
				var type when type == typeof(RatingPeriodItem) => new RatingPeriodItemFactory(),
				var type when type == typeof(LobbyItem) => new LobbyItemFactory(),
				var type when type == typeof(SessionPageItem) => new SessionPageItemFactory(),
				var type when type == typeof(MatchSessionHeadItem) => new MatchSessionHeadItemFactory(),
				var type when type == typeof(MatchSessionRevisionItem) => new MatchSessionRevisionItemFactory(),
				var type when type == typeof(PlayerParticipationItem) => new PlayerParticipationItemFactory(),
				var type when type == typeof(LobbyReceipt) => new LobbyReceiptFactory(),
				var type when type == typeof(QueueTicketItem) => new QueueTicketItemFactory(),
				var type when type == typeof(TurnRegistrationItem) => new TurnRegistrationItemFactory(),
				_ => throw new InvalidOperationException($"Unknown item type '{typeof(T)}'")
			};
			return (IItemFactory<T>)factory;
		}
	}
}
