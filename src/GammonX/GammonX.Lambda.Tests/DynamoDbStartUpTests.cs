using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb;
using GammonX.DynamoDb.Extensions;
using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;
using GammonX.Models.Enums;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Lambda.Tests;

public class DynamoDbStartUpTests
{
    [Fact]
    public void IdenticalNamesAreRejectedBeforeConnecting()
    {
        Assert.Throws<ArgumentException>(() => Configure("same", "same"));
    }

    [Fact]
    public async Task StartupRejectsAnExistingTableWithoutTheDiscoveryIndex()
    {
        // Arrange
        var name = $"test-live-{Guid.NewGuid():N}";
        using var services = Configure("", name);
        var client = services.GetRequiredService<IAmazonDynamoDB>();
        try
        {
            await client.CreateTableAsync(new CreateTableRequest
            {
                TableName = name,
                AttributeDefinitions = [new("PK", ScalarAttributeType.S), new("SK", ScalarAttributeType.S)],
                KeySchema = [new("PK", KeyType.HASH), new("SK", KeyType.RANGE)],
                BillingMode = BillingMode.PAY_PER_REQUEST
            }, TestContext.Current.CancellationToken);

            // Act
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Startup.ConfigureDynamoDbTableAsync(services));

            // Assert
            Assert.Contains(name, error.Message);
        }
        finally
        {
            await DeleteTestTableAsync(client, name);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InitializationIsIndependentAndRepeatable(bool history, bool live)
    {
        // Arrange
        var suffix = Guid.NewGuid().ToString("N");
        var historicalName = $"test-history-{suffix}";
        var liveName = $"test-live-{suffix}";
        using var provider = Configure(history ? historicalName : "", live ? liveName : "");
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var client = services.GetService<IAmazonDynamoDB>();
        var token = TestContext.Current.CancellationToken;
        try
        {
            // Act
            await Task.WhenAll(Startup.ConfigureDynamoDbTableAsync(services), Startup.ConfigureDynamoDbTableAsync(services));
            await Startup.ConfigureDynamoDbTableAsync(services);

            // Assert
            Assert.Equal(history || live, client != null);
            var repository = services.GetService<IDynamoDbRepository>();
            Assert.Equal(history || live, repository != null);
            var player = new PlayerItem { Id = Guid.NewGuid(), UserName = "test", CreatedAt = DateTime.UtcNow };
            var reservation = new PlayerParticipationItem(player.Id, Guid.NewGuid(), null);
            if (history)
            {
                await repository!.SaveAsync(player);
                Assert.Equal(player.Id, (await repository.ReadAsync<PlayerItem>(player.Id, player.SK, token))!.Id);
            }

            if (live)
            {
                await repository!.SaveAsync(reservation);
                Assert.Equal(reservation, await repository.ReadAsync<PlayerParticipationItem>(player.Id, reservation.SK, token));
            }

            if (history && live)
            {
                Assert.False((await client!.GetItemAsync(historicalName, Key(reservation), true, token)).IsItemSet);
                var key = new Dictionary<string, AttributeValue> { ["PK"] = new(player.PK), ["SK"] = new(player.SK) };
                Assert.False((await client.GetItemAsync(liveName, key, true, token)).IsItemSet);
            }
        }
        finally
        {
            if (history)
            {
                await DeleteTestTableAsync(client!, historicalName);
            }
            if (live)
            {
                await DeleteTestTableAsync(client!, liveName);
            }
        }
    }

    [Fact]
    public async Task IndexPagesAndConditionalWritesUseTheLiveTable()
    {
        // Arrange
        var name = $"test-live-{Guid.NewGuid():N}";
        using var services = Configure("", name);
        var table = services.GetRequiredService<IDynamoDbRepository>();
        var client = services.GetRequiredService<IAmazonDynamoDB>();
        var token = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var matchId = Guid.NewGuid();
        var playerId = Guid.NewGuid();
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var session = new MatchSessionHeadItem(matchId, 0);
        var revision = new MatchSessionRevisionItem(matchId, 1, 1, "{}");
        var turn = new TurnRegistrationItem(matchId, playerId, Guid.NewGuid(), "move", now, now.AddMinutes(1), false, null, null);
        var ticket = new QueueTicketItem(first, playerId, MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame, now, now, 1000, null);
        var lobby = new MatchLobbyItem(matchId, playerId, null, ticket.Variant, ticket.Mode, ticket.Type, default, now);
        try
        {
            await Startup.ConfigureDynamoDbTableAsync(services);
            await table.TransactPutAsync([
                DynamoDbPutOperation.Create(ticket with { TicketId = second }),
                DynamoDbPutOperation.Create(ticket),
                DynamoDbPutOperation.Create(ticket with { TicketId = Guid.NewGuid(), MatchId = matchId }),
                DynamoDbPutOperation.Create(lobby),
                DynamoDbPutOperation.Create(turn),
                DynamoDbPutOperation.Create(session),
                DynamoDbPutOperation.Create(revision)
            ]);

            // Act
            var page = await table.QueryIndexPageAsync<QueueTicketItem>(ticket.GSI1PK!, 1, cancellationToken: token);
            var next = await table.QueryIndexPageAsync<QueueTicketItem>(ticket.GSI1PK!, 2, cursor: page.LastEvaluatedKey, cancellationToken: token);

            // Assert
            Assert.Equal(ticket.PK, Assert.Single(page.Items)["PK"].S);
            Assert.Equal((ticket with { TicketId = second }).PK, Assert.Single(next.Items)["PK"].S);
            var previous = LiveStateItem.IndexUpperBound(now.AddTicks(-1));
            Assert.Empty((await table.QueryIndexPageAsync<MatchLobbyItem>(lobby.GSI1PK, 2, previous, cancellationToken: token)).Items);
            Assert.Single((await table.QueryIndexPageAsync<MatchLobbyItem>(lobby.GSI1PK, 2, LiveStateItem.IndexUpperBound(now), cancellationToken: token)).Items);
            Assert.Single((await table.QueryIndexPageAsync<TurnRegistrationItem>(turn.GSI1PK, 2, LiveStateItem.IndexUpperBound(now), cancellationToken: token)).Items);

            var changes = new TransactWriteItem[]
            {
                new() { ConditionCheck = new() { TableName = name, Key = Key(revision), ConditionExpression = "attribute_exists(PK)" } },
                new() { Update = new() { TableName = name, Key = Key(session), UpdateExpression = "SET CurrentRevision = :r",
                    ExpressionAttributeValues = new() { [":r"] = new() { N = "1" } } } },
                new() { Delete = new() { TableName = name, Key = Key(turn), ConditionExpression = "attribute_exists(PK)" } }
            };
            await table.TransactWriteAsync(DynamoDbTableType.LiveState, changes, token);
            Assert.Null(await table.ReadAsync<TurnRegistrationItem>(matchId, turn.SK, token));
            changes[1].Update.ExpressionAttributeValues[":r"].N = "2";
            await Assert.ThrowsAsync<TransactionCanceledException>(() => table.TransactWriteAsync(DynamoDbTableType.LiveState, changes, token));
            Assert.Equal(1, (await table.ReadAsync<MatchSessionHeadItem>(matchId, session.SK, token))!.CurrentRevision);
        }
        finally
        {
            await DeleteTestTableAsync(client, name);
        }
    }

    private static ServiceProvider Configure(string history, string live)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DYNAMODB_TABLENAME"] = history,
            ["DYNAMODB_LIVESTATE_TABLENAME"] = live,
            ["DYNAMODB_SERVICEURL"] = "http://127.0.0.1:8000",
            ["AWS_ACCESS_KEY_ID"] = "local",
            ["AWS_SECRET_ACCESS_KEY"] = "local"
        }).Build();
        var services = new ServiceCollection();
        services.AddConditionalDynamoDb(config);
        return services.BuildServiceProvider();
    }

    private static Dictionary<string, AttributeValue> Key(LiveStateItem item)
    {
        return new() { ["PK"] = new(item.PK), ["SK"] = new(item.SK) };
    }

    private static async Task DeleteTestTableAsync(IAmazonDynamoDB client, string name)
    {
        try
        {
            await client.DeleteTableAsync(name, CancellationToken.None);
        }
        catch (ResourceNotFoundException)
        {
            // Initialization may have failed before this test's table was created.
        }
    }
}
