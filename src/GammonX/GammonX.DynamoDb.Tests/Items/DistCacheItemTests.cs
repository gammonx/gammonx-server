using GammonX.DynamoDb.Items;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items;

public class DistCacheItemTests
{
    [Fact]
    public void QueueTicketIsIndexedOnlyWhilePending()
    {
        var now = DateTimeOffset.UtcNow;
        var ticket = new QueueTicketItem(Guid.NewGuid(), Guid.NewGuid(), MatchVariant.Tavli, MatchModus.Ranked,
            MatchType.CashGame, now, now.AddSeconds(5), 1350.5, null);
        var partition = $"QUEUE#{(int)ticket.Variant}#{(int)ticket.Mode}#{(int)ticket.Type}";
        var sort = $"{now.UtcTicks:D19}#{ticket.TicketId:N}";

        AssertMapping(ticket, $"TICKET#{ticket.TicketId:N}", "TICKET", partition, sort);
        AssertMapping(ticket with { MatchId = Guid.NewGuid() }, ticket.PK, "TICKET");
    }

    [Fact]
    public void PlayerParticipationUsesOneKeyAcrossMatches()
    {
        var reservation = new PlayerParticipationItem(Guid.NewGuid(), Guid.NewGuid(), null);
        var partition = $"PLAYER#{reservation.PlayerId:N}";

        AssertMapping(reservation, partition, "PARTICIPATION");
        AssertMapping(reservation with { MatchId = Guid.NewGuid() }, partition, "PARTICIPATION");
    }

    [Fact]
    public void MatchLobbyIsIndexedByStartDeadlineInTheShardOfItsMatch()
    {
        var lobby = new LobbyItem(ShardedId(7), Guid.NewGuid(), Guid.NewGuid(), MatchVariant.Tavli,
            MatchModus.Normal, MatchType.CashGame, BotLevel.Medium, DateTimeOffset.UtcNow);

        AssertMapping(lobby, $"MATCH#{lobby.MatchId:N}", "LOBBY", "LOBBY_EXPIRY#07", $"{lobby.ExpiresAt.UtcTicks:D19}#{lobby.MatchId:N}");
    }

    [Fact]
    public void MatchSessionHeadRecordsTheCurrentRevision()
    {
        var head = new MatchSessionHeadItem(Guid.NewGuid(), 42);

        AssertMapping(head, $"MATCH#{head.MatchId:N}", "SESSION");
    }

    [Fact]
    public void MatchSessionRevisionStoresTheVersionedSnapshot()
    {
        var revision = new MatchSessionRevisionItem(Guid.NewGuid(), 42, "eyJ0dXJuIjozfQ==");

        AssertMapping(revision, $"MATCH#{revision.MatchId:N}", "REV#0000000000000000042");
    }

    [Fact]
    public void TurnRegistrationMovesFromWarningTimeToExpiryInTheShardOfItsMatch()
    {
        var now = DateTimeOffset.UtcNow;
        // Shards wrap around after 16, so 0x23 selects shard 3.
        var turn = new TurnRegistrationItem(ShardedId(0x23), Guid.NewGuid(), Guid.NewGuid(), "move", now,
            now.AddSeconds(10), false, Guid.NewGuid(), 7);
        var partition = $"MATCH#{turn.MatchId:N}";
        var sort = $"TURN#{turn.PlayerId:N}";
        var suffix = $"#{turn.MatchId:N}#{turn.PlayerId:N}";

        AssertMapping(turn, partition, sort, "TURN_DUE#03", $"{turn.WarnAt.UtcTicks:D19}{suffix}");
        AssertMapping(turn with { WarningSent = true }, partition, sort, "TURN_DUE#03", $"{turn.ExpiresAt.UtcTicks:D19}{suffix}");

        var takeover = turn.ExpiresAt.AddSeconds(30);
        var claimed = turn with { ExpiryClaimId = Guid.NewGuid(), ExpiryClaimUntil = takeover };
        AssertMapping(claimed, partition, sort, "TURN_DUE#03", $"{takeover.UtcTicks:D19}{suffix}");
    }

    private static Guid ShardedId(int leadingValue)
    {
        // The shard is the Guid's first four bytes, read little-endian, modulo 16.
        var random = Guid.NewGuid().ToByteArray();
        return new Guid(leadingValue, 0, 0, random[8..]);
    }

    private static void AssertMapping<T>(T item, string partition, string sort, string? indexPartition = null,
        string? indexSort = null) where T : DistCacheItem
    {
        var factory = ItemFactoryCreator.Create<T>();
        var attributes = factory.CreateItem(item);
        var restored = factory.CreateItem(attributes);

        Assert.Equal(DynamoDbTableType.DistCache, factory.TableType);
        Assert.Equal(item, restored);
        Assert.Equal(item.ItemType, attributes["ItemType"].S);
        Assert.Equal(partition, attributes["PK"].S);
        Assert.Equal(sort, attributes["SK"].S);
        Assert.Equal(indexPartition, attributes.GetValueOrDefault("GSI1PK")?.S);
        Assert.Equal(indexSort, attributes.GetValueOrDefault("GSI1SK")?.S);
    }
}
