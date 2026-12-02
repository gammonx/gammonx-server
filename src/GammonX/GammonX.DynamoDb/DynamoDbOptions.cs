namespace GammonX.DynamoDb
{
	public class DynamoDbOptions
	{
		public string AWS_ACCESS_KEY_ID { get; set; } = string.Empty;

		public string AWS_SECRET_ACCESS_KEY { get; set; } = string.Empty;

		public string DYNAMODB_SERVICEURL { get; set; } = string.Empty;

		public string DYNAMODB_TABLENAME { get; set; } = string.Empty;

		/// <summary>
		/// Optional live matchmaking, session and deadline table.
		/// </summary>
		public string DYNAMODB_LIVESTATE_TABLENAME { get; set; } = string.Empty;

		public string REGION { get; set; } = string.Empty;

		/// <summary>
		/// Whether any configured table needs a DynamoDB client.
		/// </summary>
		public bool Required => !string.IsNullOrEmpty(DYNAMODB_TABLENAME) || !string.IsNullOrEmpty(DYNAMODB_LIVESTATE_TABLENAME);

		/// <summary>
		/// Maps logical tables to their configured physical names.
		/// </summary>
		/// <returns>Table names for repository routing. Empty names disable a table.</returns>
		public IReadOnlyDictionary<DynamoDbTableType, string> GetTableNames()
		{
			ValidateTableNames();
			return new Dictionary<DynamoDbTableType, string>
			{
				[DynamoDbTableType.Historical] = DYNAMODB_TABLENAME,
				[DynamoDbTableType.DistCache] = DYNAMODB_LIVESTATE_TABLENAME
			};
		}

		internal void ValidateTableNames()
		{
			if (!string.IsNullOrEmpty(DYNAMODB_TABLENAME) && DYNAMODB_TABLENAME == DYNAMODB_LIVESTATE_TABLENAME)
			{
				throw new ArgumentException("The historical and live-state tables must have different names.");
			}
			if (DYNAMODB_TABLENAME?.Trim() != DYNAMODB_TABLENAME || DYNAMODB_LIVESTATE_TABLENAME?.Trim() != DYNAMODB_LIVESTATE_TABLENAME)
			{
				throw new ArgumentException("DynamoDB table names cannot contain surrounding whitespace.");
			}
		}
	}
}
