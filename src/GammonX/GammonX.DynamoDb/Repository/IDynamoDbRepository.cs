using Amazon.DynamoDBv2.Model;

﻿namespace GammonX.DynamoDb.Repository
{
	/// <summary>
	/// Provides capabilities to interact with the GammonX dynamo db table.
	/// </summary>
	public interface IDynamoDbRepository
	{
		#region Generic ItemType

        /// <summary>
		/// Strongly reads one item by its exact key from its assigned table.
		/// </summary>
		/// <typeparam name="T">Item type.</typeparam>
		/// <param name="partitionId">Partition key guid.</param>
		/// <param name="sortKey">Sort key string.</param>
		/// <param name="cancellationToken">Cancellation token.</param>
		/// <returns>The item of type <typeparamref name="T"/> or null if not found.</returns>
        Task<T?> ReadAsync<T>(Guid partitionId, string sortKey, CancellationToken cancellationToken = default) where T : class;

		/// <summary>
		/// Gets items of <typeparamref name="T"/> by its PK and SKPrefix.
		/// </summary>
		/// <typeparam name="T">Item Type.</typeparam>
		/// <param name="pkId">Primary key guid.</param>
		/// <returns>A list of items matching the given <paramref name="pkId"/> and sk prefix.</returns>
		Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId);

		/// <summary>
		/// Gets a list of <typeparamref name="T"/> by its PK and SK.
		/// </summary>
		/// <typeparam name="T">Item Type.</typeparam>
		/// <param name="pkId">Primary key guid</param>
		/// <param name="sk">Secondary key.</param>
		/// <returns>An lost of <typeparamref name="T"/> items. matching the given <paramref name="pkId"/> and <paramref name="sk"/>.</returns>
		Task<IEnumerable<T>> GetItemsAsync<T>(Guid pkId, string sk);

        /// <summary>
        /// Gets items of <typeparamref name="T"/> by its GSI1PK and GSI1SKPrefix.
        /// </summary>
        /// <typeparam name="T">Item Type.</typeparam>
        /// <param name="gsi1PkId">Primary key guid.</param>
        /// <returns>A list of items matching the given <paramref name="gsi1PkId"/> and sk prefix.</returns>
        Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId);

		/// <summary>
		/// Gets items of <typeparamref name="T"/> by its GSI1PK and starting with <paramref name="gsi1SK"/>.
		/// </summary>
		/// <typeparam name="T">Item Type.</typeparam>
		/// <param name="gsi1PkId">Primary key guid.</param>
		/// <param name="gsi1SK">Sort key to search for.</param>
		/// <returns>A list of items matching the given <paramref name="gsi1PkId"/> and <paramref name="gsi1SK"/>.</returns>
		Task<IEnumerable<T>> GetItemsByGSIPKAsync<T>(Guid gsi1PkId, string gsi1SK);

		/// <summary>
		/// Saves the item of given <typeparamref name="T"/>.
		/// </summary>
		/// <typeparam name="T">Item type.</typeparam>
		/// <param name="item">Item to persist.</param>
		/// <returns>A task to be awaited.</returns>
		Task SaveAsync<T>(T item);

		/// <summary>
		/// Deletes the item of given <typeparamref name="T"/> with the specified <paramref name="pkId"/>.
		/// </summary>
		/// <typeparam name="T">Item type.</typeparam>
		/// <param name="pkId">Primary key guid.</param>
		/// <param name="sk">Secondary key string.</param>
		/// <returns>Returns a boolean indicating delete success.</returns>
		Task<bool> DeleteAsync<T>(Guid pkId, string sk);

        /// <summary>
        /// Deletes the specified items in DynamoDB batch-write chunks.
        /// </summary>
        /// <typeparam name="T">Item type.</typeparam>
        /// <param name="keys">Primary and secondary keys of the items to delete.</param>
        /// <returns>A task to be awaited.</returns>
        Task BatchDeleteAsync<T>(IEnumerable<(Guid PkId, string Sk)> keys);

        /// <summary>
        /// Retrieves items of type <typeparamref name="T"/> identified by the specified partition key and sort key, using a strongly consistent read.
        /// </summary>
        /// <typeparam name="T">The type of the items to retrieve.</typeparam>
        /// <param name="pkId">The partition key of the items to retrieve.</param>
        /// <param name="sk">The sort key of the items to retrieve.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains the retrieved items of type <typeparamref name="T"/>.</returns>
        Task<IEnumerable<T>> GetItemsConsistentlyAsync<T>(Guid pkId, string sk);

        /// <summary>
        /// Atomically persists all specified put operations.
        /// </summary>
        /// <param name="operations">Typed put operations to persist.</param>
        /// <returns>A task to be awaited.</returns>
        Task TransactPutAsync(IEnumerable<DynamoDbPutOperation> operations);

        /// <summary>
        /// Executes conditional operations confined to the selected logical table.
        /// </summary>
        /// <param name="tableType">The type of the table to operate on.</param>
        /// <param name="operations">The operations to execute.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task to be awaited.</returns>
        Task TransactWriteAsync(
            DynamoDbTableType tableType,
            IReadOnlyCollection<TransactWriteItem> operations,
            CancellationToken cancellationToken = default);

        /// <summary>Reads one ordered page from the secondary index.</summary>
        /// <typeparam name="T">Item type selecting the table.</typeparam>
        /// <param name="partition">Formatted index partition.</param>
        /// <param name="limit">Maximum number of items per page.</param>
        /// <param name="upperBound">Optional inclusive index sort key limit.</param>
        /// <param name="cursor">Continuation key from the preceding page.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The page of attributes and its continuation key.</returns>
        Task<QueryResponse> QueryIndexPageAsync<T>(
            string partition,
            int limit,
            string? upperBound = null,
            Dictionary<string, AttributeValue>? cursor = null,
            CancellationToken cancellationToken = default);

        #endregion Generic ItemType
    }
}
