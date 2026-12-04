using System.Globalization;

using Amazon.DynamoDBv2.Model;

using GammonX.Models.Contracts;

using Xunit;

namespace GammonX.Integration.Tests.Distributed;

public sealed partial class SessionTests
{
    private static readonly TimeSpan ReceiptRetention = TimeSpan.FromDays(1);

    private static readonly TimeSpan SessionRetention = TimeSpan.FromDays(7);

    [Fact]
    public async Task CacheItemsExpireAndFinishedGamesAreNotWrittenAgain()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var fixture = new DistMatchmakingStub();
        await fixture.StartAsync(token);
        using var services = Clients(fixture);
        var repository = Repository(services);
        var started = fixture.Clock.GetUtcNow();
        var (id, player, _) = await StartTimedGameAsync(fixture, services, token);
        await using (var lease = await repository.AcquireStateAsync(id, token))
        {
            // Finish the first game and start the second, so the match holds one finished and one active game.
            var match = lease.Get()!;
            match.ResignGame(player);
            match.Player1.AcceptNextGame();
            match.Player2.AcceptNextGame();
            match.StartNextGame(match.Player1.Id);
            await lease.CommitAsync();
        }

        var requestId = Guid.NewGuid();
        var join = new DistLobbyCommand(RequestId: requestId, Queue: Normal);
        Assert.Equal(CacheOperationOutcome.Ok, (await fixture.CommandAsync(LobbyCommands.Join, join, Guid.NewGuid(), token)).Outcome);
        var historyWritesBefore = fixture.HistoryWrites;

        // Act
        await using (var lease = await repository.AcquireStateAsync(id, token))
        {
            var match = lease.Get()!;
            var activePlayer = match.GetGameSession(2)!.ActivePlayer;
            match.RollDices(activePlayer);
            await lease.CommitAsync();
        }

        var finished = fixture.Clock.GetUtcNow();
        var matchItems = await fixture.ReadCachePartitionAsync($"MATCH#{id:N}", token);
        var lobbyReceipt = Assert.Single(await fixture.ReadCachePartitionAsync($"REQUEST#{requestId:N}", token));

        // Assert
        // Only the active game's page changed; the finished game's page is already stored with the same address.
        Assert.Equal(1, fixture.HistoryWrites - historyWritesBefore);
        var head = Assert.Single(matchItems, item => item["SK"].S == "SESSION");
        AssertExpiry(head, started + SessionRetention, finished + SessionRetention);
        var revisions = matchItems.Where(item => item["SK"].S.StartsWith("REV#", StringComparison.Ordinal)).ToArray();
        var pages = matchItems.Where(item => item["SK"].S.StartsWith("PAGE#", StringComparison.Ordinal)).ToArray();
        var receipts = matchItems.Where(item => item["SK"].S.StartsWith("MUTATION#", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(revisions);
        Assert.NotEmpty(pages);
        Assert.NotEmpty(receipts);
        Assert.All(revisions, item => AssertExpiry(item, started + SessionRetention, finished + SessionRetention));
        Assert.All(pages, item => AssertExpiry(item, started + SessionRetention, finished + SessionRetention));
        Assert.All(receipts, item => AssertExpiry(item, started + ReceiptRetention, finished + ReceiptRetention));
        AssertExpiry(lobbyReceipt, started + ReceiptRetention, finished + ReceiptRetention);
        // Items with an explicit delete path carry no expiry.
        var registrations = matchItems.Where(item => item["SK"].S.StartsWith("TURN#", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(registrations);
        Assert.All(registrations, item => Assert.False(item.ContainsKey("Ttl")));
    }

    private static void AssertExpiry(Dictionary<string, AttributeValue> item, DateTimeOffset earliest, DateTimeOffset latest)
    {
        Assert.True(item.TryGetValue("Ttl", out var ttl), $"Item '{item["SK"].S}' has no Ttl attribute.");
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(ttl.N, CultureInfo.InvariantCulture));
        // TTL is stored in whole seconds, so the lower bound allows for the truncated fraction.
        Assert.InRange(expiresAt, earliest.AddSeconds(-1), latest);
    }
}
