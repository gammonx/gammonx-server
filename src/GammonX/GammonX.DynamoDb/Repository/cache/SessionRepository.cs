using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Microsoft.Extensions.Options;

namespace GammonX.DynamoDb.Repository;

/// <inheritdoc />
public sealed class SessionRepository(
    IDynamoDbRepository repository, 
    IAmazonDynamoDB db, 
    IOptions<DynamoDbOptions> options,
    LobbyRepository lobbies,
    TimeProvider clock)
    : ICacheRepository
{
    private readonly string _table = options.Value.DYNAMODB_CACHE_TABLENAME;
    
    private const int MaxPayloadBytes = 256 * 1024;
    private const string Absent = "attribute_not_exists(PK)";
    private const string Exists = "attribute_exists(PK)";
    private const string PublicationPartition = "SESSION_RESULTS";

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
        
        if (operation == SessionCommands.Results)
        {
            return (TResult)(DistResultBase)await ReadPublicationsAsync(sessionCommand.Id, token);
        }

        if (sessionCommand.Id == Guid.Empty)
        {
            return (TResult)(DistResultBase)new DistSessionResult(CacheOperationOutcome.Invalid);
        }

        var result = operation switch
        {
            SessionCommands.Player => await ReadPlayerAsync(sessionCommand.Id, token),
            SessionCommands.ReadHistory or SessionCommands.WriteHistory => await HistoryAsync(operation, sessionCommand, token),
            SessionCommands.Read => await ReadAsync(sessionCommand, token),
            SessionCommands.ReadMutation => await ReadMutationAsync(sessionCommand, null, token),
            SessionCommands.AcknowledgeResult => await AcknowledgeAsync(sessionCommand.Id, token),
            SessionCommands.Commit or SessionCommands.Remove => await MutateAsync(operation, sessionCommand, token),
            _ => new DistSessionResult(CacheOperationOutcome.Invalid)
        };
        return (TResult)(DistResultBase)result;
    }

    private async Task<DistSessionResult> ReadPlayerAsync(Guid player, CancellationToken token)
    {
        var matches = await db.QueryAsync(new QueryRequest
        {
            TableName = _table, ConsistentRead = true, Limit = 1,
            KeyConditionExpression = $"{KeyAttributes.PK} = :player",
            ExpressionAttributeValues = new() { [":player"] = new(CacheKeyFactory.SessionPlayerPartition(player)) }
        }, token);
        
        return matches.Items?.FirstOrDefault() is { } row
            ? new(CacheOperationOutcome.Ok, MatchId: Guid.Parse(row[KeyAttributes.SK].S))
            : new(CacheOperationOutcome.Missing);
    }

    private async Task<DistSessionResult> ReadAsync(DistSessionCommand command, CancellationToken token)
    {
        var revision = command.Revision;
        if (revision == 0)
        {
            var head = await repository.ReadAsync<MatchSessionHeadItem>(command.Id, CacheKeyFactory.SessionSortKey, token);
            revision = head?.CurrentRevision ?? 0;
            if (revision <= 0)
            {
                return new(CacheOperationOutcome.Missing, Revision: LogicalRevision(revision));
            }

            var state = await ReadRevisionAsync(command.Id, revision, token);
            return new(CacheOperationOutcome.Ok, Revision: revision, State: state ?? throw new InvalidDataException("Missing committed session revision."));
        }

        var snapshot = await ReadRevisionAsync(command.Id, revision, token);
        return snapshot == null ? new(CacheOperationOutcome.Missing) : new(CacheOperationOutcome.Ok, Revision: revision, State: snapshot);
    }

    private async Task<DistSessionResult> MutateAsync(string operation, DistSessionCommand command, CancellationToken token)
    {
        var committing = operation == SessionCommands.Commit;
        var state = command.State;
        if (command.RequestId == Guid.Empty || 
            command.Revision < 0 ||
            (committing ? !ValidState(command.Id, state) || 
            command.UnstartedOnly || 
            command.ExpiredAtUtc.HasValue : state != null || 
            command.ExpiredAtUtc.HasValue && 
            !command.UnstartedOnly))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var bytes = state == null ? null : JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web);
        if (bytes?.Length > MaxPayloadBytes)
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, command }, JsonSerializerOptions.Web)));

        for (var attempt = 0; ; attempt++)
        {
            var receipt = await ReadMutationAsync(command, fingerprint, token);
            if (receipt.Outcome != CacheOperationOutcome.Missing)
            {
                return receipt;
            }

            var head = await repository.ReadAsync<MatchSessionHeadItem>(command.Id, CacheKeyFactory.SessionSortKey, token);
            var storedRevision = head?.CurrentRevision ?? 0;
            var observed = LogicalRevision(storedRevision);
            if (command.Revision != observed || storedRevision < 0)
            {
                return await ConflictOrReplayAsync(command, fingerprint, observed, token);
            }

            var previous = storedRevision == 0 ? null : await ReadRevisionAsync(command.Id, storedRevision, token)
                ?? throw new InvalidDataException("Missing committed session revision.");
            var lobby = previous?.StartedAt == null
                ? await repository.ReadAsync<LobbyItem>(command.Id, CacheKeyFactory.LobbySortKey, token)
                : null;
            var writes = new List<TransactWriteItem>();
            var next = checked(observed + 1);
            var terminal = state?.EndedAt != null;

            if (committing)
            {
                if (!CanCommit(previous, state!, lobby))
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }

                foreach (var hash in state!.Games.Select(game => game.HistoryHead).OfType<string>().Distinct())
                {
                    if (await ReadChunkAsync(command.Id, hash, token) == null)
                    {
                        return new(CacheOperationOutcome.Missing);
                    }
                }

                if (lobby != null)
                {
                    var key = Key(lobby.PK, lobby.SK);
                    foreach (var player in Humans(lobby, null))
                    {
                        var reservation = await repository.ReadAsync<PlayerParticipationItem>(player, CacheKeyFactory.ParticipationSortKey, token);
                        if (reservation?.MatchId != command.Id)
                        {
                            return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                        }

                        writes.Add(new() { ConditionCheck = new()
                        {
                            TableName = _table, Key = Key(reservation.PK, reservation.SK), ConditionExpression = "MatchId = :match",
                            ExpressionAttributeValues = new() { [":match"] = new(command.Id.ToString("D")) }
                        } });
                    }

                    if (state.StartedAt != null)
                    {
                        writes.Add(Delete(key, Exists));
                    }
                    else
                    {
                        writes.Add(new() { ConditionCheck = new() { TableName = _table, Key = key, ConditionExpression = Exists } });
                    }
                }

                writes.Add(Put(new MatchSessionRevisionItem(command.Id, next, Convert.ToBase64String(bytes!)), Absent));
                var gameRound = CompletedGameRound(previous, state);
                if (gameRound != 0 || terminal)
                {
                    var publication = new TerminalSessionResult(command.RequestId, command.Id, next, gameRound, terminal);
                    var item = PublicationKey(publication.Id);
                    item["Publication"] = new(JsonSerializer.Serialize(publication, JsonSerializerOptions.Web));
                    writes.Add(new() { Put = new() { TableName = _table, Item = item, ConditionExpression = Absent } });
                }
            }
            else
            {
                if ((previous == null && lobby == null) ||
                    (command.UnstartedOnly && (lobby == null || previous?.StartedAt != null)) ||
                    (command.ExpiredAtUtc is { } cutoff && (lobby!.ExpiresAt.UtcDateTime > cutoff || lobby.ExpiresAt > clock.GetUtcNow())))
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }

                if (lobby != null)
                {
                    writes.Add(Delete(Key(lobby.PK, lobby.SK), Exists));
                }
            }

            if (!committing || terminal)
            {
                foreach (var player in Humans(lobby, previous ?? state))
                {
                    await lobbies.ReleaseAsync(new(player, OtherId: command.Id), writes, token);
                }
            }

            // A retired head fences all later writes for this lobby, including leases from before its first join.
            var nextHead = committing && !terminal ? next : -next;
            var headWrite = Put(new MatchSessionHeadItem(command.Id, nextHead), head == null ? Absent : "CurrentRevision = :previous");
            if (head != null)
            {
                headWrite.Put.ExpressionAttributeValues = new() { [":previous"] = Number(storedRevision) };
            }

            writes.Add(headWrite);
            IndexChanges(writes, command.Id, previous, terminal ? null : state);
            var committed = LogicalRevision(nextHead);
            var mutation = MutationKey(command);
            mutation["Fingerprint"] = new(fingerprint);
            mutation["Revision"] = Number(committed);
            writes.Add(new() { Put = new() { TableName = _table, Item = mutation, ConditionExpression = Absent } });

            try
            {
                await repository.TransactWriteAsync(DynamoDbTableType.DistCache, writes, token);
                return new(CacheOperationOutcome.Ok, Revision: committed);
            }
            catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(reason =>
                reason.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
            {
                if (attempt == 7)
                {
                    return await ConflictOrReplayAsync(command, fingerprint, observed, token);
                }
            }
            catch (TransactionConflictException) when (attempt < 7)
            {
                // Retry the storage transaction using the original mutation identity.
            }

            await Task.Delay(10 * (attempt + 1), token);
        }
    }

    private bool CanCommit(SessionState? previous, SessionState state, LobbyItem? lobby)
    {
        if (previous != null && (previous.EndedAt != null ||
            (previous.StartedAt != null && previous.StartedAt != state.StartedAt) ||
            !SameSeat(previous.Player1!, previous.First, state.Player1!, state.First) ||
            !SameSeat(previous.Player2!, previous.Second, state.Player2!, state.Second) ||
            previous.Variant != state.Variant || previous.Modus != state.Modus || previous.Type != state.Type || previous.BotLevel != state.BotLevel))
        {
            return false;
        }

        if (previous?.StartedAt != null)
        {
            return true;
        }

        if (state.EndedAt != null || lobby == null || lobby.ExpiresAt <= clock.GetUtcNow() ||
            lobby.Variant != state.Variant || lobby.Mode != state.Modus || lobby.Type != state.Type || lobby.BotLevel != state.BotLevel ||
            lobby.SecondPlayerId is not Guid second || state.Player1!.Id == Guid.Empty)
        {
            return false;
        }

        var firstSeat = state.Player1.Id;
        var secondSeat = state.Player2!.Id;
        var validFirst = firstSeat == lobby.FirstPlayerId || firstSeat == second;
        var validSecond = secondSeat == Guid.Empty || secondSeat != firstSeat && (secondSeat == lobby.FirstPlayerId || secondSeat == second);
        var bot = lobby.BotLevel != BotLevel.Unknown ? second : Guid.Empty;
        return validFirst && validSecond && state.First.IsBot == (firstSeat == bot && bot != Guid.Empty) &&
            state.Second.IsBot == (secondSeat == bot && bot != Guid.Empty) &&
            (state.StartedAt == null || secondSeat != Guid.Empty);
    }

    private static bool SameSeat(PlayerContract before, SeatState oldSeat, PlayerContract after, SeatState newSeat)
    {
        return before.Id == Guid.Empty || before.Id == after.Id && oldSeat.IsBot == newSeat.IsBot;
    }

    private static bool ValidState(Guid id, SessionState? state)
    {
        return state?.Id == id && state.Player1 != null && state.Player2 != null && state.First != null && state.Second != null &&
            state.Games != null && state.Games.All(game => game != null && game.MatchId == id &&
                game.Events is { Length: 0 } && (game.HistoryHead == null || ValidHash(game.HistoryHead))) &&
            (state.StartedAt == null ? state.Games.Length == 0 && state.GameRound == 1 : state.Games.Length > 0 && state.Games.Length == state.GameRound) &&
            (state.EndedAt == null || state.StartedAt != null && state.Winner.HasValue && state.Loser.HasValue);
    }

    private static int CompletedGameRound(SessionState? previous, SessionState state)
    {
        var index = state.Games.Length - 1;
        if (index < 0 || state.Games[index].Phase != GamePhase.GameOver)
        {
            return 0;
        }

        return previous?.Games.ElementAtOrDefault(index)?.Phase == GamePhase.GameOver ? 0 : index + 1;
    }

    private static IEnumerable<Guid> Humans(LobbyItem? lobby, SessionState? state)
    {
        if (lobby != null)
        {
            yield return lobby.FirstPlayerId;
            if (lobby.BotLevel == BotLevel.Unknown && lobby.SecondPlayerId is Guid second)
            {
                yield return second;
            }

            yield break;
        }

        if (state?.First.IsBot == false && state.Player1!.Id != Guid.Empty)
        {
            yield return state.Player1.Id;
        }

        if (state?.Second.IsBot == false && state.Player2!.Id != Guid.Empty)
        {
            yield return state.Player2.Id;
        }
    }

    private async Task<SessionState?> ReadRevisionAsync(Guid id, long revision, CancellationToken token)
    {
        var item = await repository.ReadAsync<MatchSessionRevisionItem>(id, string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.RevisionSortFormat, revision), token);
        return item == null ? null : JsonSerializer.Deserialize<SessionState>(Convert.FromBase64String(item.Snapshot), JsonSerializerOptions.Web);
    }

    private async Task<DistSessionResult> ConflictOrReplayAsync(DistSessionCommand command, string fingerprint, long revision, CancellationToken token)
    {
        var receipt = await ReadMutationAsync(command, fingerprint, token);
        return receipt.Outcome == CacheOperationOutcome.Missing ? new(CacheOperationOutcome.Conflict, Revision: revision) : receipt;
    }

    private async Task<DistSessionResult> ReadMutationAsync(DistSessionCommand command, string? fingerprint, CancellationToken token)
    {
        if (command.RequestId == Guid.Empty)
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var stored = await db.GetItemAsync(new GetItemRequest
        {
            TableName = _table, Key = MutationKey(command), ConsistentRead = true
        }, token);
        if (stored.Item is not { Count: > 0 } row)
        {
            return new(CacheOperationOutcome.Missing);
        }

        return fingerprint == null || row["Fingerprint"].S == fingerprint
            ? new(CacheOperationOutcome.Ok, Revision: long.Parse(row["Revision"].N, CultureInfo.InvariantCulture))
            : new(CacheOperationOutcome.Conflict);
    }

    private async Task<DistSessionResult> ReadPublicationsAsync(Guid cursor, CancellationToken token)
    {
        var results = await db.QueryAsync(new QueryRequest
        {
            TableName = _table, ConsistentRead = true, Limit = 32,
            KeyConditionExpression = $"{KeyAttributes.PK} = :pending",
            ExpressionAttributeValues = new() { [":pending"] = new(PublicationPartition) },
            ExclusiveStartKey = cursor == Guid.Empty ? null : PublicationKey(cursor)
        }, token);
        var publications = results.Items?.Select(row =>
            JsonSerializer.Deserialize<TerminalSessionResult>(row["Publication"].S, JsonSerializerOptions.Web)!).ToArray() ?? [];
        Guid? next = results.LastEvaluatedKey is { Count: > 0 } key ? Guid.Parse(key[KeyAttributes.SK].S) : null;
        return new(CacheOperationOutcome.Ok, Publications: publications, Next: next);
    }

    private async Task<DistSessionResult> AcknowledgeAsync(Guid id, CancellationToken token)
    {
        await db.DeleteItemAsync(new DeleteItemRequest { TableName = _table, Key = PublicationKey(id) }, token);
        return new(CacheOperationOutcome.Ok);
    }

    private static Dictionary<string, AttributeValue> MutationKey(DistSessionCommand command)
    {
        return Key(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.MatchPartitionFormat, command.Id), $"MUTATION#{command.RequestId:N}");
    }

    private static Dictionary<string, AttributeValue> PublicationKey(Guid id)
    {
        return Key(PublicationPartition, id.ToString("N"));
    }

    private static Dictionary<string, AttributeValue> Key(string partition, string sort)
    {
        return new() { [KeyAttributes.PK] = new(partition), [KeyAttributes.SK] = new(sort) };
    }

    private TransactWriteItem Delete(Dictionary<string, AttributeValue> key, string condition)
    {
        return new() { Delete = new() { TableName = _table, Key = key, ConditionExpression = condition } };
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
        
        if ((previous == null) != (state == null))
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
        return Humans(null, state);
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
        return storedRevision < 0 ? checked(-storedRevision) : storedRevision;
    }

    private static bool ValidHash(string? hash)
    {
        return hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);
    }
}
