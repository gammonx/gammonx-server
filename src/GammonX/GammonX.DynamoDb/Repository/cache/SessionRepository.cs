using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository;

/// <inheritdoc />
public sealed class SessionRepository(
    IDynamoDbRepository repository, 
    IAmazonDynamoDB db, 
    IOptions<DynamoDbOptions> options)
    : ICacheRepository
{
    private readonly string _table = options.Value.DYNAMODB_CACHE_TABLENAME;
    
    private const int MaxPayloadBytes = 256 * 1024;

    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync<TCommand, TResult>(
        string operation, 
        Guid? actor, 
        TCommand command, 
        CancellationToken token)
        where TResult : DistResultBase
    {
        var sessionCommand = command as DistSessionCommand;
        ArgumentNullException.ThrowIfNull(sessionCommand, nameof(command));

        if (operation == SessionCommands.Count)
        {
            var getReq = new GetItemRequest { TableName = _table, Key = CacheKeyFactory.SessionCountKey(), ConsistentRead = true };
            var count = await db.GetItemAsync(getReq, token);
            var itemCount = int.Parse(count.Item?.GetValueOrDefault("Total")?.N ?? "0", CultureInfo.InvariantCulture);
            return (TResult)(new DistSessionResult(CacheOperationOutcome.Ok, Count: itemCount) as DistResultBase);
        }
        
        if (sessionCommand.Id == Guid.Empty)
        {
            return (TResult)(new DistSessionResult(CacheOperationOutcome.Invalid) as DistResultBase);
        }
        
        if (operation == SessionCommands.Player)
        {
            var queryReq = new QueryRequest
            {
                TableName = _table, ConsistentRead = true, Limit = 1,
                KeyConditionExpression = $"{KeyAttributes.PK} = :player",
                ExpressionAttributeValues = new() { [":player"] = new(CacheKeyFactory.SessionPlayerPartition(sessionCommand.Id)) }
            };
            var matches = await db.QueryAsync(queryReq, token);
            
            return matches.Items?.FirstOrDefault() is { } row
                ? (TResult)(new DistSessionResult(CacheOperationOutcome.Ok, MatchId: Guid.Parse(row[KeyAttributes.SK].S)) as DistResultBase)
                : (TResult)(new DistSessionResult(CacheOperationOutcome.Missing) as DistResultBase);
        }

        if (operation is SessionCommands.ReadHistory or SessionCommands.WriteHistory)
        {
            return (TResult)(await HistoryAsync(operation, sessionCommand, token) as DistResultBase);
        }

        // A conditional conflict may also be a replay of a committed HTTP request.
        for (var attempt = 0; ; attempt++)
        {
            var head = await repository.ReadAsync<MatchSessionHeadItem>(sessionCommand.Id, CacheKeyFactory.SessionSortKey, token);
            var revision = head?.CurrentRevision ?? 0;
            var live = revision > 0;
            // A tombstone stores the negated last live revision. Removal consumes the following
            // logical revision, so a lease acquired before removal cannot publish over it.
            var observedRevision = LogicalRevision(revision);
            var prior = live 
                ? await repository.ReadAsync<MatchSessionRevisionItem>(sessionCommand.Id, string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.RevisionSortFormat, revision), token)
                : null;
            
            if (live && prior == null)
            {
                throw new InvalidDataException("Missing committed session revision.");
            }
            
            var previous = prior == null ? null : JsonSerializer.Deserialize<SessionState>(Convert.FromBase64String(prior.Snapshot), JsonSerializerOptions.Web);
            if (operation == SessionCommands.Read)
            {
                return (TResult)(new DistSessionResult(live ? CacheOperationOutcome.Ok : CacheOperationOutcome.Missing, Revision: observedRevision, State: previous) as DistResultBase);
            }

            var writes = new List<TransactWriteItem>();
            SessionState? state = null;
            long next;
            
            if (operation == SessionCommands.Commit)
            {
                state = sessionCommand.State;
                if (sessionCommand.Revision < 1 || state?.Id != sessionCommand.Id ||
                    state.Player1 == null || state.Player2 == null || state.First == null || state.Second == null ||
                    state.Games == null || state.Games.Any(game => game == null || game.MatchId != sessionCommand.Id ||
                        game.Events is not { Length: 0 } || game.HistoryHead != null && !ValidHash(game.HistoryHead)))
                {
                    return (TResult)(new DistSessionResult(CacheOperationOutcome.Invalid) as DistResultBase);
                }
                
                var bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web);
                if (bytes.Length > MaxPayloadBytes)
                {
                    return (TResult)(new DistSessionResult(CacheOperationOutcome.Invalid) as DistResultBase);
                }
                
                var document = Convert.ToBase64String(bytes);
                if (sessionCommand.Revision == revision && prior?.Snapshot == document)
                {
                    return (TResult)(new DistSessionResult(CacheOperationOutcome.Ok, Revision: revision) as DistResultBase);
                }
                
                if (sessionCommand.Revision - 1 != observedRevision)
                {
                    return (TResult)(new DistSessionResult(CacheOperationOutcome.Conflict) as DistResultBase);
                }
                
                foreach (var hash in state.Games.Select(game => game.HistoryHead).OfType<string>().Distinct())
                {
                    if (await ReadChunkAsync(sessionCommand.Id, hash, token) == null)
                    {
                        return (TResult)(new DistSessionResult(CacheOperationOutcome.Missing) as DistResultBase);
                    }
                }
                
                next = sessionCommand.Revision;
                var revItem = new MatchSessionRevisionItem(sessionCommand.Id, next, document);
                var put = Put(revItem, $"attribute_not_exists({KeyAttributes.PK})");
                writes.Add(put);
            }
            else if (operation == SessionCommands.Remove)
            {
                if (sessionCommand.Revision <= 0 || !live || revision != sessionCommand.Revision)
                {
                    var replay = sessionCommand.Revision > 0 && revision == -sessionCommand.Revision;
                    return (TResult)(new DistSessionResult(replay ? CacheOperationOutcome.Ok : CacheOperationOutcome.Conflict,
                        Revision: observedRevision) as DistResultBase);
                }
                
                // Retain a fence so a stale lease cannot recreate the removed revision.
                next = -revision;
            }
            else
            {
                return (TResult)(new DistSessionResult(CacheOperationOutcome.Invalid) as DistResultBase);
            }

            var condition = head == null ? $"attribute_not_exists({KeyAttributes.PK})" : "CurrentRevision = :previous";
            var writeHead = Put(new MatchSessionHeadItem(sessionCommand.Id, next), condition);
            if (head != null)
            {
                writeHead.Put.ExpressionAttributeValues = new() { [":previous"] = Number(revision) };
            }
            
            writes.Add(writeHead);
            IndexChanges(writes, sessionCommand.Id, previous, state);
            
            try
            {
                await repository.TransactWriteAsync(DynamoDbTableType.DistCache, writes, token);
                return (TResult)(new DistSessionResult(CacheOperationOutcome.Ok, Revision: LogicalRevision(next)) as DistResultBase);
            }
            catch (TransactionCanceledException ex) when (attempt < 7 && ex.CancellationReasons?.Any(reason =>
                reason.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
            {
                await Task.Delay(10 * (attempt + 1), token);
            }
            catch (TransactionConflictException) when (attempt < 7)
            {
                await Task.Delay(10 * (attempt + 1), token);
            }
        }
    }

    private async Task<DistSessionResult> HistoryAsync(string operation, DistSessionCommand request, CancellationToken token)
    {
        if (!ValidHash(request.Hash))
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        if (operation == SessionCommands.ReadHistory)
        {
            var item = await ReadChunkAsync(request.Id, request.Hash!, token);
            return item == null ? new(CacheOperationOutcome.Missing) :
                new(CacheOperationOutcome.Ok, History: JsonSerializer.Deserialize<GameHistoryChunk>(Convert.FromBase64String(item.Data), JsonSerializerOptions.Web));
        }
        
        var chunk = request.History;
        if (chunk?.Events is not { Length: > 0 and <= GameHistoryChunk.MaxEvents } ||
            chunk.Next != null && !ValidHash(chunk.Next) || chunk.Address() != request.Hash)
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        var bytes = JsonSerializer.SerializeToUtf8Bytes(chunk, JsonSerializerOptions.Web);
        if (bytes.Length > MaxPayloadBytes)
        {
            return new(CacheOperationOutcome.Invalid);
        }
        
        if (chunk.Next != null && await ReadChunkAsync(request.Id, chunk.Next, token) == null)
        {
            return new(CacheOperationOutcome.Missing);
        }
        
        // Identical addresses have identical bytes and successors, including on retry.
        var page = new SessionPageItem(request.Id, request.Hash!, chunk.Next, Convert.ToBase64String(bytes));
        await repository.TransactWriteAsync(DynamoDbTableType.DistCache, [Put(page, null)], token);
        return new(CacheOperationOutcome.Ok);
    }

    private Task<SessionPageItem?> ReadChunkAsync(Guid id, string hash, CancellationToken token)
    {
        return repository.ReadAsync<SessionPageItem>(id, string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.PageSortFormat, hash), token);
    }

    private void IndexChanges(List<TransactWriteItem> writes, Guid id, SessionState? previous, SessionState? state)
    {
        var before = Players(previous);
        var after = Players(state);
        foreach (var player in before.Except(after))
        {
            writes.Add(new() { Delete = new() { TableName = _table, Key = CacheKeyFactory.SessionPlayerKey(player, id) } });
        }
        
        foreach (var player in after.Except(before))
        {
            writes.Add(new() { Put = new() { TableName = _table, Item = CacheKeyFactory.SessionPlayerKey(player, id) } });
        }
        
        if (previous == null || state == null)
        {
            writes.Add(new() { Update = new()
            {
                TableName = _table, Key = CacheKeyFactory.SessionCountKey(), UpdateExpression = "ADD #total :delta",
                ExpressionAttributeNames = new() { ["#total"] = "Total" },
                ExpressionAttributeValues = new() { [":delta"] = Number(state == null ? -1 : 1) }
            } });
        }
    }

    private static IEnumerable<Guid> Players(SessionState? state)
    {
        return new[] { state?.Player1?.Id, state?.Player2?.Id }.OfType<Guid>().Where(id => id != Guid.Empty);
    }

    private static AttributeValue Number(long value)
    {
        return new() { N = value.ToString(CultureInfo.InvariantCulture) };
    }

    private TransactWriteItem Put<T>(T item, string? condition) where T : DistCacheItem
    {
        return new() { Put = new() { TableName = _table, Item = ItemFactoryCreator.Create<T>().CreateItem(item), ConditionExpression = condition } };
    }

    private static long LogicalRevision(long storedRevision)
    {
        return storedRevision < 0 ? checked(1 - storedRevision) : storedRevision;
    }

    private static bool ValidHash(string? hash)
    {
        return hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);
    }
}
