using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Services
{
	public static class DynamoDbInitializer
	{
		/// <summary>
        /// Creates each configured table and waits for its indexes to become usable.
        /// </summary>
        /// <param name="client">DynamoDB client.</param>
        /// <param name="options">Configured physical table names.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task completing once the tables and indexes are active.</returns>
        public static async Task EnsureTablesExistAsync(IAmazonDynamoDB client, DynamoDbOptions options, CancellationToken cancellationToken = default)
        {
            foreach (var name in options.GetTableNames().Values)
            {
                if (!string.IsNullOrEmpty(name))
                {
                    await EnsureTableAsync(client, name, cancellationToken);
                }
            }
        }

        private static async Task EnsureTableAsync(IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));

            var token = timeout.Token;
            var schema = CreateSchema(tableName);

            while (true)
            {
                try
                {
                    var table = (await client.DescribeTableAsync(tableName, token)).Table;
                    if (table.TableStatus == TableStatus.ACTIVE)
                    {
                        var index = table.GlobalSecondaryIndexes?.FirstOrDefault(candidate => candidate.IndexName == "GSI1");
                        if (index == null || !HasKeys(table.KeySchema, KeyAttributes.PK, KeyAttributes.SK) || !HasKeys(index.KeySchema, KeyAttributes.GSI1PK, KeyAttributes.GSI1SK) ||
                            index.Projection.ProjectionType != ProjectionType.ALL ||
                            schema.AttributeDefinitions.Any(expected => !table.AttributeDefinitions.Any(actual =>
                                actual.AttributeName == expected.AttributeName && actual.AttributeType == expected.AttributeType)))
                        {
                            throw new InvalidOperationException($"Table '{tableName}' has an incompatible key or index schema.");
                        }
                        if (index.IndexStatus == IndexStatus.ACTIVE)
                        {
                            return;
                        }
                    }
                }
                catch (ResourceNotFoundException)
                {
                    try
                    {
                        await client.CreateTableAsync(schema, token);
                    }
                    catch (ResourceInUseException)
                    {
                        // A concurrent initializer has already started creating this table.
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }
        }

        private static bool HasKeys(List<KeySchemaElement> keys, string partition, string sort)
        {
            return
                keys.Count == 2 &&
                keys.Any(key => key.KeyType == KeyType.HASH &&
                key.AttributeName == partition) &&
                keys.Any(key => key.KeyType == KeyType.RANGE &&
                key.AttributeName == sort);
        }

        private static CreateTableRequest CreateSchema(string tableName)
        {
            return new CreateTableRequest
			{
				TableName = tableName,
				AttributeDefinitions = new List<AttributeDefinition>
				{
					new(KeyAttributes.PK, ScalarAttributeType.S),
					new(KeyAttributes.SK, ScalarAttributeType.S),
					new(KeyAttributes.GSI1PK, ScalarAttributeType.S),
					new(KeyAttributes.GSI1SK, ScalarAttributeType.S),
				},
				KeySchema = new List<KeySchemaElement>
				{
					new(KeyAttributes.PK, KeyType.HASH),
					new(KeyAttributes.SK, KeyType.RANGE)
				},
				GlobalSecondaryIndexes = new List<GlobalSecondaryIndex>
				{
					new GlobalSecondaryIndex
					{
						IndexName = "GSI1",
						KeySchema = new List<KeySchemaElement>
						{
							new(KeyAttributes.GSI1PK, KeyType.HASH),
							new(KeyAttributes.GSI1SK, KeyType.RANGE)
						},
						Projection = new Projection
						{
							ProjectionType = ProjectionType.ALL
						},
					}
				},
				BillingMode = BillingMode.PAY_PER_REQUEST,
			};
		}
	}
}
