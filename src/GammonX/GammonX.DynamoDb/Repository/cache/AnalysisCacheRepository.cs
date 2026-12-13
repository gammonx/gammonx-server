using System.Globalization;

using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository;

/// <summary>
/// Caches match analyses in the cache table; see <see cref="AnalysisCommands" />.
/// </summary>
/// <remarks>
/// An entry is a single item with the GZip-compressed analysis JSON as a binary attribute. It expires
/// <see cref="CacheRetention.Analyses" /> after it was written. TTL deletion lags behind, so reads check the expiry.
/// </remarks>
public sealed class AnalysisCacheRepository(
    IAmazonDynamoDB db,
    IOptions<DynamoDbOptions> options,
    TimeProvider clock)
    : ICacheRepository
{
    /// <summary>
    /// Gets the largest compressed analysis a put accepts; it keeps the item below the DynamoDB limit of 400 KB.
    /// </summary>
    public const int MaxDataBytes = 350 * 1024;

    private const string DataAttribute = "Data";

    private readonly string _table = options.Value.DYNAMODB_CACHE_TABLENAME;

    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync<TCommand, TResult>(
        string operation,
        Guid? actor,
        TCommand request,
        CancellationToken token)
        where TResult : DistResultBase
    {
        var command = request as DistAnalysisCommand;
        ArgumentNullException.ThrowIfNull(command, nameof(request));

        var isValidKey = command.MatchId != Guid.Empty && !string.IsNullOrEmpty(command.Version);
        var result = (isValidKey, operation) switch
        {
            (true, AnalysisCommands.Get) => await GetAsync(command, token),
            (true, AnalysisCommands.Put) => await PutAsync(command, token),
            _ => new DistAnalysisResult(CacheOperationOutcome.Invalid)
        };

        return (TResult)(DistResultBase)result;
    }

    private async Task<DistAnalysisResult> GetAsync(DistAnalysisCommand command, CancellationToken token)
    {
        var request = new GetItemRequest
        {
            TableName = _table,
            Key = CacheKeyFactory.AnalysisKey(command.MatchId, command.Version)
        };
        var response = await db.GetItemAsync(request, token);

        var item = response.Item;
        var isStored = item is { Count: > 0 } && item.ContainsKey(DataAttribute);
        if (!isStored || IsExpired(item!))
        {
            return new DistAnalysisResult(CacheOperationOutcome.Missing);
        }

        var data = Convert.ToBase64String(item![DataAttribute].B.ToArray());
        return new DistAnalysisResult(CacheOperationOutcome.Ok, data);
    }

    private async Task<DistAnalysisResult> PutAsync(DistAnalysisCommand command, CancellationToken token)
    {
        var data = Decode(command.Data);
        var isValidData = data is { Length: > 0 and <= MaxDataBytes };
        if (!isValidData)
        {
            return new DistAnalysisResult(CacheOperationOutcome.Invalid);
        }

        var item = CacheKeyFactory.AnalysisKey(command.MatchId, command.Version);
        item["ItemType"] = new AttributeValue(ItemTypes.MatchAnalysisItemType);
        item[DataAttribute] = new AttributeValue { B = new MemoryStream(data!) };
        CacheRetention.ExpireAfter(item, clock.GetUtcNow(), CacheRetention.Analyses);

        var request = new PutItemRequest { TableName = _table, Item = item };
        await db.PutItemAsync(request, token);
        return new DistAnalysisResult(CacheOperationOutcome.Ok);
    }

    private bool IsExpired(Dictionary<string, AttributeValue> item)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var isExpired = item.TryGetValue(CacheRetention.TimeToLiveAttribute, out var ttl) &&
            long.TryParse(ttl.N, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expiresAt) &&
            expiresAt <= now;
        return isExpired;
    }

    private static byte[]? Decode(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
