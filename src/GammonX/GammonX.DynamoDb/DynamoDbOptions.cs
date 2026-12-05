namespace GammonX.DynamoDb
{
	public class DynamoDbOptions
	{
		private const string LocalCacheType = "LOCAL";

		private const string DistributedCacheType = "DISTRIBUTED";

		public string AWS_ACCESS_KEY_ID { get; set; } = string.Empty;

		public string AWS_SECRET_ACCESS_KEY { get; set; } = string.Empty;

		public string DYNAMODB_SERVICEURL { get; set; } = string.Empty;

		public string DYNAMODB_TABLENAME { get; set; } = string.Empty;

		/// <summary>
		/// Gets or sets the live matchmaking, session and deadline table.
		/// Only used when <see cref="CACHE_TYPE"/> is <c>DISTRIBUTED</c>.
		/// </summary>
		public string DYNAMODB_CACHE_TABLENAME { get; set; } = string.Empty;

		/// <summary>
		/// Gets or sets the cache type, <c>LOCAL</c> (default) or <c>DISTRIBUTED</c>. It must match the game service's
		/// <c>GAME_SERVICE__CACHE_TYPE</c>. Only <c>DISTRIBUTED</c> uses <see cref="DYNAMODB_CACHE_TABLENAME"/>.
		/// </summary>
		public string CACHE_TYPE { get; set; } = LocalCacheType;

		public string REGION { get; set; } = string.Empty;

		/// <summary>
		/// Gets whether the distributed cache table is in use.
		/// </summary>
		public bool IsDistributedCache => string.Equals(CACHE_TYPE?.Trim(), DistributedCacheType, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Gets whether any table in use needs a DynamoDB client.
		/// </summary>
		public bool Required => !string.IsNullOrEmpty(DYNAMODB_TABLENAME) || (IsDistributedCache && !string.IsNullOrEmpty(DYNAMODB_CACHE_TABLENAME));

		/// <summary>
		/// Maps logical tables to their configured physical names.
		/// </summary>
		/// <returns>
		/// Table names for repository routing. Empty names disable a table; the cache table is disabled unless
		/// <see cref="CACHE_TYPE"/> is <c>DISTRIBUTED</c>.
		/// </returns>
		/// <exception cref="ArgumentException">Thrown if the cache type or the table names are invalid.</exception>
		public IReadOnlyDictionary<DynamoDbTableType, string> GetTableNames()
		{
			ValidateCacheType();
			ValidateTableNames();

			var cacheTableName = IsDistributedCache ? DYNAMODB_CACHE_TABLENAME : string.Empty;
			return new Dictionary<DynamoDbTableType, string>
			{
				[DynamoDbTableType.Storage] = DYNAMODB_TABLENAME,
				[DynamoDbTableType.DistCache] = cacheTableName
			};
		}

		internal void ValidateCacheType()
		{
			var isLocalCache = string.IsNullOrWhiteSpace(CACHE_TYPE) || string.Equals(CACHE_TYPE.Trim(), LocalCacheType, StringComparison.OrdinalIgnoreCase);
			if (!isLocalCache && !IsDistributedCache)
			{
				throw new ArgumentException("AWS__CACHE_TYPE must be LOCAL or DISTRIBUTED.");
			}

			var cacheTableMissing = IsDistributedCache && string.IsNullOrEmpty(DYNAMODB_CACHE_TABLENAME);
			if (cacheTableMissing)
			{
				throw new ArgumentException("AWS__CACHE_TYPE=DISTRIBUTED requires AWS__DYNAMODB_CACHE_TABLENAME.");
			}
		}

		internal void ValidateTableNames()
		{
			if (!string.IsNullOrEmpty(DYNAMODB_TABLENAME) && DYNAMODB_TABLENAME == DYNAMODB_CACHE_TABLENAME)
			{
				throw new ArgumentException("The storage and cache tables must have different names.");
			}
			if (DYNAMODB_TABLENAME.Trim() != DYNAMODB_TABLENAME || DYNAMODB_CACHE_TABLENAME?.Trim() != DYNAMODB_CACHE_TABLENAME)
			{
				throw new ArgumentException("DynamoDB table names cannot contain surrounding whitespace.");
			}
		}
	}
}
