using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DataModel;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository
{
	/// <inheritdoc />
	public class DynamoDbRepository : IDynamoDbRepository
	{
		private const int MaxBatchWriteAttempts = 5;

		private readonly IAmazonDynamoDB _client;

		private readonly IReadOnlyDictionary<DynamoDbTableType, string> _tables;

		/// <summary>Routes operations using the table assigned to each item factory.</summary>
		/// <param name="client">DynamoDB client.</param>
		/// <param name="tables">Configured physical names indexed by logical table.</param>
		public DynamoDbRepository(IAmazonDynamoDB client, IReadOnlyDictionary<DynamoDbTableType, string> tables)
		{
			_client = client;
			_tables = tables;
		}

		/// <summary>
		/// Constructs the repository from the existing context and options registration.
		/// </summary>
		/// <param name="client">DynamoDB client.</param>
		/// <param name="context">Existing DynamoDB context.</param>
		/// <param name="options">Configured table names.</param>
		public DynamoDbRepository(
			IAmazonDynamoDB client,
			IDynamoDBContext context,
			IOptions<DynamoDbOptions> options)
			: this(client, options.Value.GetTableNames())
		{
		}

		#region Generic ItemType

		/// <inheritdoc />
		public async Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var pk = string.Format(factory.PKFormat, pkId);
			var sk = factory.SKPrefix;
			var request = new QueryRequest
			{
				TableName = TableName(factory.TableType),
				KeyConditionExpression = $"{KeyAttributes.PK} = :pk and begins_with({KeyAttributes.SK}, :skPrefix)",
				ExpressionAttributeValues = new Dictionary<string, AttributeValue>
				{
					{ ":pk", new AttributeValue(pk) },
					{ ":skPrefix", new AttributeValue(sk) }
				}
			};
			return await QueryAllAsync(request, factory);
		}

		/// <inheritdoc />
		public async Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId, string sk)
		{
			return await GetItemsAsync<T>(pkId, sk, false);
		}

		/// <inheritdoc />
		public async Task<IEnumerable<T>> GetItemsConsistentlyAsync<T>(Guid pkId, string sk)
		{
			return await GetItemsAsync<T>(pkId, sk, true);
		}

		/// <inheritdoc />
		public async Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var gsi1PK = string.Format(factory.GSI1PKFormat, gsi1PkId);
			var gsi1SK = factory.GSI1SKPrefix;
			var request = new QueryRequest
			{
				TableName = TableName(factory.TableType),
				IndexName = "GSI1",
				KeyConditionExpression = $"{KeyAttributes.GSI1PK} = :gsi1pk and begins_with({KeyAttributes.GSI1SK}, :gsi1skPrefix)",
				ExpressionAttributeValues = new Dictionary<string, AttributeValue>
				{
					{ ":gsi1pk", new AttributeValue(gsi1PK) },
					{ ":gsi1skPrefix", new AttributeValue(gsi1SK) }
				}
			};
			return await QueryAllAsync(request, factory);
		}

		/// <inheritdoc />
		public async Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId, string gsi1Sk)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var gsi1PK = string.Format(factory.GSI1PKFormat, gsi1PkId);
			var request = new QueryRequest
			{
				TableName = TableName(factory.TableType),
				IndexName = "GSI1",
				KeyConditionExpression = $"{KeyAttributes.GSI1PK} = :gsi1pk and begins_with({KeyAttributes.GSI1SK}, :gsi1sk)",
				ExpressionAttributeValues = new Dictionary<string, AttributeValue>
				{
					{ ":gsi1pk", new AttributeValue(gsi1PK) },
					{ ":gsi1sk", new AttributeValue(gsi1Sk) }
				}
			};
			return await QueryAllAsync(request, factory);
		}

		/// <inheritdoc />
		public async Task SaveAsync<T>(T item)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var itemDict = factory.CreateItem(item);
			var request = new PutItemRequest
			{
				TableName = TableName(factory.TableType),
				Item = itemDict
			};
			await _client.PutItemAsync(request);
		}

		/// <inheritdoc />
		public async Task<bool> DeleteAsync<T>(Guid pkId, string sk)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var deletePlayerReq = new DeleteItemRequest
			{
				TableName = TableName(factory.TableType),
				Key = CreateKey(factory, pkId, sk)
			};
			var response = await _client.DeleteItemAsync(deletePlayerReq);
			return response.HttpStatusCode == System.Net.HttpStatusCode.OK;
		}

		/// <inheritdoc />
		public async Task BatchDeleteAsync<T>(IEnumerable<(Guid PkId, string Sk)> keys)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var tableName = TableName(factory.TableType);
			var writeRequests = keys.Select(key => new WriteRequest
			{
				DeleteRequest = new DeleteRequest
				{
					Key = CreateKey(factory, key.PkId, key.Sk)
				}
			});

			foreach (var chunk in writeRequests.Chunk(25))
			{
				var pending = chunk.ToList();

				for (var attempt = 1; pending.Count > 0; attempt++)
				{
					if (attempt > MaxBatchWriteAttempts)
					{
						throw new InvalidOperationException($"Failed to delete {pending.Count} '{typeof(T).Name}' items after {MaxBatchWriteAttempts} attempts.");
					}

					var response = await _client.BatchWriteItemAsync(new BatchWriteItemRequest
					{
						RequestItems = new Dictionary<string, List<WriteRequest>>
						{
							{ tableName, pending }
						}
					});

					pending = response.UnprocessedItems.TryGetValue(tableName, out var unprocessed)
						? unprocessed
						: [];

					if (pending.Count > 0)
					{
						var backoffMs = (1 << (attempt - 1)) * 25 + Random.Shared.Next(0, 25);
						await Task.Delay(backoffMs);
					}
				}
			}
		}

		/// <inheritdoc />
		public async Task TransactPutAsync(IEnumerable<DynamoDbPutOperation> operations)
		{
			var puts = operations.ToList();
			if (puts.Count is 0 or > 100)
			{
				throw new ArgumentOutOfRangeException(nameof(operations));
			}

			var tableType = puts[0].TableType;
			if (puts.Any(put => put.TableType != tableType))
			{
				throw new ArgumentException("A transaction must target one logical table.", nameof(operations));
			}

			var tableName = TableName(tableType);
			var transactionItems = puts.Select(operation =>
			{
				var put = new Put
				{
					TableName = tableName,
					Item = operation.Item,
					ConditionExpression = operation.ConditionExpression
				};

				if (operation.ExpressionAttributeNames.Count > 0)
				{
					put.ExpressionAttributeNames = new Dictionary<string, string>(operation.ExpressionAttributeNames);
				}

				if (operation.ExpressionAttributeValues.Count > 0)
				{
					put.ExpressionAttributeValues = new Dictionary<string, AttributeValue>(operation.ExpressionAttributeValues);
				}

				return new TransactWriteItem { Put = put };
			}).ToList();

			await TransactWriteAsync(tableType, transactionItems);
		}

		/// <inheritdoc />
		public Task TransactWriteAsync(
			DynamoDbTableType tableType,
			IReadOnlyCollection<TransactWriteItem> operations,
			CancellationToken cancellationToken = default)
		{
			var tableName = TableName(tableType);
			ArgumentNullException.ThrowIfNull(operations);

			if (operations.Count is 0 or > 100)
			{
				throw new ArgumentOutOfRangeException(nameof(operations), "A DynamoDB transaction must contain between 1 and 100 operations.");
			}

			foreach (var item in operations)
			{
				if ((item.Put != null && item.Put.TableName != tableName) ||
					(item.Update != null && item.Update.TableName != tableName) ||
					(item.Delete != null && item.Delete.TableName != tableName) ||
					(item.ConditionCheck != null && item.ConditionCheck.TableName != tableName))
				{
					throw new ArgumentException("Transaction actions must target the configured table.", nameof(operations));
				}
			}

			return _client.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = operations.ToList() }, cancellationToken);
		}

		/// <inheritdoc />
		public async Task<T?> ReadAsync<T>(Guid partitionId, string sortKey, CancellationToken cancellationToken = default) where T : class
		{
			var factory = ItemFactoryCreator.Create<T>();
			var result = await _client.GetItemAsync(new GetItemRequest
			{
				TableName = TableName(factory.TableType),
				Key = CreateKey(factory, partitionId, sortKey),
				ConsistentRead = true
			}, cancellationToken);
			return result.Item is { Count: > 0 } ? factory.CreateItem(result.Item) : null;
		}

		/// <inheritdoc />
		public Task<QueryResponse> QueryIndexPageAsync<T>(string partition, int limit, string? upperBound = null,
			Dictionary<string, AttributeValue>? cursor = null, CancellationToken cancellationToken = default)
		{
			ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
			var request = new QueryRequest
			{
				TableName = TableName(ItemFactoryCreator.Create<T>().TableType),
				IndexName = "GSI1",
				Limit = limit,
				ExclusiveStartKey = cursor,
				KeyConditionExpression = $"{KeyAttributes.GSI1PK} = :pk",
				ExpressionAttributeValues = new() { [":pk"] = new(partition) }
			};
			if (upperBound != null)
			{
				request.KeyConditionExpression += $" AND {KeyAttributes.GSI1SK} <= :end";
				request.ExpressionAttributeValues[":end"] = new(upperBound);
			}
			return _client.QueryAsync(request, cancellationToken);
		}

		private async Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId, string sk, bool consistentRead)
		{
			var factory = ItemFactoryCreator.Create<T>();
			var pk = string.Format(factory.PKFormat, pkId);
			var request = new QueryRequest
			{
				TableName = TableName(factory.TableType),
				ConsistentRead = consistentRead,
				KeyConditionExpression = $"{KeyAttributes.PK} = :pk and begins_with({KeyAttributes.SK}, :skPrefix)",
				ExpressionAttributeValues = new Dictionary<string, AttributeValue>
				{
					{ ":pk", new AttributeValue(pk) },
					{ ":skPrefix", new AttributeValue(sk) }
				}
			};
			return await QueryAllAsync(request, factory);
		}

		private string TableName(DynamoDbTableType type)
		{
			if (_tables.TryGetValue(type, out var table) && !string.IsNullOrEmpty(table))
			{
				return table;
			}

			throw new InvalidOperationException($"The {type} DynamoDB table is not configured.");
		}

		private async Task<IEnumerable<T>> QueryAllAsync<T>(QueryRequest request, IItemFactory<T> factory)
		{
			var items = new List<T>();

			do
			{
				var response = await _client.QueryAsync(request);
				items.AddRange(response.Items.Select(factory.CreateItem));
				request.ExclusiveStartKey = response.LastEvaluatedKey;
			} while (request.ExclusiveStartKey?.Count > 0);

			return items;
		}

		private static Dictionary<string, AttributeValue> CreateKey<T>(IItemFactory<T> factory, Guid pkId, string sk)
		{
			return new Dictionary<string, AttributeValue>
			{
				{ KeyAttributes.PK, new AttributeValue(string.Format(factory.PKFormat, pkId)) },
				{ KeyAttributes.SK, new AttributeValue(sk) }
			};
		}

		#endregion Generic ItemType
	}
}
