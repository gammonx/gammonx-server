using System.Globalization;
using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Helpers;

namespace GammonX.DynamoDb.Repository;

public sealed partial class SessionRepository
{
    private static readonly TimeSpan WarningClaimDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ExpiryClaimDuration = TimeSpan.FromSeconds(30);

    private sealed record DueCursor(long Cutoff, long Due, Guid MatchId, Guid PlayerId);

    private async Task<DistSessionResult> ReadDueDeadlinesAsync(DistSessionCommand command, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var cutoff = command.DueThrough is { } requested && requested < now ? requested : now;

        var firstShard = 0;
        Dictionary<string, AttributeValue>? start = null;
        if (command.Cursor != null)
        {
            try
            {
                var cursor = JsonSerializer.Deserialize<DueCursor>(Convert.FromBase64String(command.Cursor));
                if (cursor == null || cursor.Cutoff != cutoff.UtcTicks || cursor.Due < 0 || cursor.Due > cursor.Cutoff ||
                    cursor.MatchId == Guid.Empty || cursor.PlayerId == Guid.Empty)
                {
                    return new(CacheOperationOutcome.Invalid);
                }

                // The cursor's match selects its shard; the page resumes after that registration.
                firstShard = CacheKeyFactory.Shard(cursor.MatchId, CacheKeyFactory.WorkShards);
                start = CacheKeyFactory.TurnKey(cursor.MatchId, cursor.PlayerId);
                start[KeyAttributes.GSI1PK] = new(CacheKeyFactory.WorkPartition(CacheKeyFactory.TurnDuePartitionFormat, firstShard));
                start[KeyAttributes.GSI1SK] = new(string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.TurnIndexSortFormat,
                    cursor.Due, cursor.MatchId, cursor.PlayerId));
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return new(CacheOperationOutcome.Invalid);
            }
        }

        const int pageSize = 32;
        var upperBound = DistCacheItem.IndexUpperBound(cutoff);
        var (items, more) = await ShardedQuery.ReadAsync(firstShard, CacheKeyFactory.WorkShards, start, pageSize, (shard, from, limit) =>
        {
            var partition = CacheKeyFactory.WorkPartition(CacheKeyFactory.TurnDuePartitionFormat, shard);
            return repository.QueryIndexPageAsync<TurnRegistrationItem>(partition, limit, upperBound, from, token);
        });
        string? next = null;
        if (more)
        {
            var parts = items[^1][KeyAttributes.GSI1SK].S.Split('#');
            var cursor = new DueCursor(cutoff.UtcTicks, long.Parse(parts[0], CultureInfo.InvariantCulture),
                Guid.ParseExact(parts[1], "N"), Guid.ParseExact(parts[2], "N"));
            next = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor));
        }

        var factory = ItemFactoryCreator.Create<TurnRegistrationItem>();
        var deadlines = items.Select(factory.CreateItem).Select(ToDeadline).ToArray();
        return new(CacheOperationOutcome.Ok, Deadlines: deadlines, Cursor: next, AsOf: cutoff);
    }

    private async Task<DistSessionResult> ClaimExpiryAsync(DistSessionCommand command, CancellationToken token)
    {
        if (!ValidExpiryClaim(command.Deadline, out var fence, out var claimId))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        // These rows are small even for a long match. Only the claimant needs the snapshot and game history.
        var registrations = await ReadRegistrationsAsync(command.Id, token);
        var registration = registrations.SingleOrDefault(item => item.PlayerId == fence.PlayerId);
        var now = clock.GetUtcNow();
        if (registration == null || registration.Generation != fence.Generation || registration.ExpiresAt > now ||
            (registration.ExpiryClaimUntil > now && registration.ExpiryClaimId != claimId))
        {
            return new(CacheOperationOutcome.Conflict);
        }

        if (registration.Action == nameof(TurnDeadlineAction.Reconnect))
        {
            // Both absences share one outcome. Wait out both grace periods and elect one registration to resolve it.
            var peer = registrations.SingleOrDefault(item => item.PlayerId != fence.PlayerId && item.Action == nameof(TurnDeadlineAction.Reconnect));
            if (peer != null && (peer.ExpiresAt > now || peer.PlayerId.CompareTo(fence.PlayerId) < 0))
            {
                return new(CacheOperationOutcome.Conflict);
            }
        }

        var until = now + ExpiryClaimDuration;
        var claimed = registration with { ExpiryClaimId = claimId, ExpiryClaimUntil = until };
        var update = new UpdateItemRequest
        {
            TableName = _table,
            Key = CacheKeyFactory.TurnKey(command.Id, fence.PlayerId),
            ConditionExpression = ExpiredDeadlineCondition + " AND (attribute_not_exists(ExpiryClaimUntil) OR ExpiryClaimUntil <= :now OR ExpiryClaimId = :claim)",
            UpdateExpression = $"SET ExpiryClaimId = :claim, ExpiryClaimUntil = :until, {KeyAttributes.GSI1SK} = :due",
            ExpressionAttributeValues = new()
            {
                [":generation"] = new(fence.Generation.ToString("D")),
                [":now"] = new(DateTimeHelper.FormatUtc(now.UtcDateTime)),
                [":claim"] = new(claimId.ToString("D")),
                [":until"] = new(DateTimeHelper.FormatUtc(until.UtcDateTime)),
                [":due"] = new(claimed.GSI1SK)
            }
        };
        try
        {
            await db.UpdateItemAsync(update, token);
            return new(CacheOperationOutcome.Ok, Deadlines: registrations.Select(ToDeadline).ToArray());
        }
        catch (ConditionalCheckFailedException)
        {
            return new(CacheOperationOutcome.Conflict);
        }
    }

    private async Task<DistSessionResult> ReleaseExpiryAsync(DistSessionCommand command, CancellationToken token)
    {
        if (!ValidExpiryClaim(command.Deadline, out var fence, out var claimId))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        // A resolved expiry consumed or replaced the registration, so only an unresolved claim is still present.
        var registration = await ReadRegistrationAsync(command.Id, fence.PlayerId, token);
        if (registration == null || registration.Generation != fence.Generation || registration.ExpiryClaimId != claimId)
        {
            return new(CacheOperationOutcome.Conflict);
        }

        // Removing the claim also fences any late mutation that still carries it.
        var released = registration with { ExpiryClaimId = null, ExpiryClaimUntil = null };
        var update = new UpdateItemRequest
        {
            TableName = _table,
            Key = CacheKeyFactory.TurnKey(command.Id, fence.PlayerId),
            ConditionExpression = "Generation = :generation AND ExpiryClaimId = :claim",
            UpdateExpression = $"SET {KeyAttributes.GSI1SK} = :due REMOVE ExpiryClaimId, ExpiryClaimUntil",
            ExpressionAttributeValues = new()
            {
                [":generation"] = new(fence.Generation.ToString("D")),
                [":claim"] = new(claimId.ToString("D")),
                [":due"] = new(released.GSI1SK)
            }
        };
        try
        {
            await db.UpdateItemAsync(update, token);
            return new(CacheOperationOutcome.Ok);
        }
        catch (ConditionalCheckFailedException)
        {
            return new(CacheOperationOutcome.Conflict);
        }
    }

    private async Task<DistSessionResult> ClaimWarningAsync(DistSessionCommand command, CancellationToken token)
    {
        if (!ValidWarningCommand(command))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var fence = command.Deadline!;
        var claim = command.WarningClaim!;
        var registration = await ReadRegistrationAsync(command.Id, fence.PlayerId, token);
        if (registration == null || registration.Generation != fence.Generation || registration.WarningSent || registration.ExpiryClaimId.HasValue)
        {
            return new(CacheOperationOutcome.Conflict);
        }

        var head = await repository.ReadAsync<MatchSessionHeadItem>(command.Id, CacheKeyFactory.SessionSortKey, token);
        var revision = head?.CurrentRevision ?? 0;
        if (revision < 0)
        {
            return new(CacheOperationOutcome.Conflict);
        }

        var state = revision == 0 ? null : await ReadRevisionAsync(command.Id, revision, token)
            ?? throw new InvalidDataException("Missing committed session revision.");
        var lobby = state?.StartedAt == null ? await repository.ReadAsync<LobbyItem>(command.Id, CacheKeyFactory.LobbySortKey, token) : null;
        var (presenceKey, stamp, players) = await ReadPresenceAsync(command.Id, token);
        var now = clock.GetUtcNow();
        var currentRecipient = players.TryGetValue(fence.PlayerId, out var presence) && presence.Connected && presence.Generation == claim.ConnectionGeneration;
        if (!currentRecipient || registration.WarnAt > now || registration.ExpiresAt <= now ||
            (state?.StartedAt == null && (lobby == null || lobby.ExpiresAt <= now)) || !StillOwes(registration, lobby, state, players))
        {
            return new(CacheOperationOutcome.Conflict);
        }

        if (registration.WarningClaimUntil > now)
        {
            return registration.WarningClaimId == claim.Id
                ? new(CacheOperationOutcome.Ok, WarningClaimUntil: registration.WarningClaimUntil, AsOf: now)
                : new(CacheOperationOutcome.Conflict);
        }

        var leaseEnd = now + WarningClaimDuration;
        var until = leaseEnd < registration.ExpiresAt ? leaseEnd : registration.ExpiresAt;
        var claimed = registration with { WarningClaimId = claim.Id, WarningClaimUntil = until };
        var claimWrite = Put(claimed, "Generation = :generation AND WarningSent = :pending AND WarnAt <= :now AND ExpiresAt > :now " +
            "AND attribute_not_exists(ExpiryClaimId) AND (attribute_not_exists(WarningClaimUntil) OR WarningClaimUntil <= :now)");
        claimWrite.Put.ExpressionAttributeValues = new()
        {
            [":generation"] = new(fence.Generation.ToString("D")),
            [":pending"] = new() { BOOL = false },
            [":now"] = new(DateTimeHelper.FormatUtc(now.UtcDateTime))
        };

        var headKey = CacheKeyFactory.MatchKey(command.Id, CacheKeyFactory.SessionSortKey);
        var writes = new List<TransactWriteItem>
        {
            claimWrite,
            Check(headKey, head == null ? Absent : "CurrentRevision = :revision", head == null ? null : new() { [":revision"] = Number(revision) }),
            Check(presenceKey, "Stamp = :stamp", new() { [":stamp"] = stamp! })
        };
        if (lobby != null)
        {
            writes.Add(Check(Key(lobby.PK, lobby.SK), Exists));
        }

        try
        {
            await repository.TransactWriteAsync(DynamoDbTableType.DistCache, writes, token);
            return new(CacheOperationOutcome.Ok, WarningClaimUntil: until, AsOf: now);
        }
        catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(reason =>
            reason.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
        {
            // A competing writer changed the obligation or claim. The next scan can discover any remaining work.
            return new(CacheOperationOutcome.Conflict);
        }
        catch (TransactionConflictException)
        {
            return new(CacheOperationOutcome.Conflict);
        }
    }

    private async Task<DistSessionResult> RecordWarningAsync(DistSessionCommand command, CancellationToken token)
    {
        if (!ValidWarningCommand(command))
        {
            return new(CacheOperationOutcome.Invalid);
        }

        var fence = command.Deadline!;
        var claim = command.WarningClaim!;
        var registration = await ReadRegistrationAsync(command.Id, fence.PlayerId, token);
        if (registration == null || registration.Generation != fence.Generation || registration.WarningClaimId != claim.Id)
        {
            return new(CacheOperationOutcome.Conflict);
        }
        if (registration.WarningSent)
        {
            return new(CacheOperationOutcome.Ok);
        }

        var delivered = registration with { WarningSent = true, WarningClaimUntil = null };
        var update = new UpdateItemRequest
        {
            TableName = _table,
            Key = CacheKeyFactory.TurnKey(command.Id, fence.PlayerId),
            ConditionExpression = "Generation = :generation AND WarningClaimId = :claim AND WarningClaimUntil > :now AND attribute_not_exists(ExpiryClaimId)",
            UpdateExpression = $"SET WarningSent = :sent, {KeyAttributes.GSI1SK} = :due REMOVE WarningClaimUntil",
            ExpressionAttributeValues = new()
            {
                [":generation"] = new(fence.Generation.ToString("D")),
                [":claim"] = new(claim.Id.ToString("D")),
                [":now"] = new(DateTimeHelper.FormatUtc(clock.GetUtcNow().UtcDateTime)),
                [":sent"] = new() { BOOL = true },
                [":due"] = new(delivered.GSI1SK)
            }
        };

        try
        {
            await db.UpdateItemAsync(update, token);
            return new(CacheOperationOutcome.Ok);
        }
        catch (ConditionalCheckFailedException)
        {
            return new(CacheOperationOutcome.Conflict);
        }
    }

    private Task<TurnRegistrationItem?> ReadRegistrationAsync(Guid matchId, Guid playerId, CancellationToken token)
    {
        var sort = string.Format(CultureInfo.InvariantCulture, CacheKeyFactory.TurnSortFormat, playerId);
        return repository.ReadAsync<TurnRegistrationItem>(matchId, sort, token);
    }

    private static bool ValidWarningCommand(DistSessionCommand command)
    {
        return command.Deadline is { } fence && fence.PlayerId != Guid.Empty && fence.Generation != Guid.Empty &&
            command.WarningClaim is { } claim && claim.Id != Guid.Empty && claim.ConnectionGeneration != Guid.Empty;
    }

    private static bool ValidExpiryClaim(SessionDeadlineFence? deadline, out SessionDeadlineFence fence, out Guid claimId)
    {
        fence = deadline!;
        claimId = deadline?.ExpiryClaimId ?? Guid.Empty;
        return deadline != null && claimId != Guid.Empty && deadline.PlayerId != Guid.Empty && deadline.Generation != Guid.Empty;
    }
}
