using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Repository;

using GammonX.Models.Contracts;

using Microsoft.Extensions.Options;

using Moq;

namespace GammonX.DynamoDb.Tests.Repository
{
    public class AnalysisCacheRepositoryTests
    {
        private const string Version = "Backgammon:net/1ply/t1";

        private static readonly DateTimeOffset Now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

        [Fact]
        public async Task APutEntryIsReadBackUntilItExpires()
        {
            // Arrange
            var matchId = Guid.NewGuid();
            var data = Convert.ToBase64String([1, 2, 3]);
            Dictionary<string, AttributeValue>? stored = null;
            var db = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            db.Setup(client => client.PutItemAsync(It.IsAny<PutItemRequest>(), It.IsAny<CancellationToken>()))
                .Callback<PutItemRequest, CancellationToken>((request, _) => stored = request.Item)
                .ReturnsAsync(new PutItemResponse());
            db.Setup(client => client.GetItemAsync(It.IsAny<GetItemRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new GetItemResponse { Item = stored });
            var clock = new FixedClock(Now);
            var repository = CreateRepository(db.Object, clock);
            var put = new DistAnalysisCommand(matchId, Version, data);
            var get = new DistAnalysisCommand(matchId, Version);

            // Act
            var putResult = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Put, null, put, CancellationToken.None);
            var hit = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Get, null, get, CancellationToken.None);
            clock.Now = Now.AddDays(1);
            var expired = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Get, null, get, CancellationToken.None);

            // Assert
            Assert.Equal(CacheOperationOutcome.Ok, putResult.Outcome);
            Assert.Equal($"ANALYSIS#{matchId:N}", stored!["PK"].S);
            Assert.StartsWith("VERSION#", stored["SK"].S);
            Assert.Equal(Now.AddDays(1).ToUnixTimeSeconds().ToString(), stored["Ttl"].N);
            Assert.Equal((CacheOperationOutcome.Ok, data), (hit.Outcome, hit.Data));
            Assert.Equal((CacheOperationOutcome.Missing, (string?)null), (expired.Outcome, expired.Data));
        }

        [Fact]
        public async Task ClaimsExpireAndOnlyTheirOwnerCanReleaseThem()
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var owner = Guid.NewGuid();
            var claim = new DistAnalysisCommand(Guid.NewGuid(), Version, OwnerId: owner, LeaseSeconds: 150);
            var db = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            var conflict = new ConditionalCheckFailedException("Another owner");
            db.SetupSequence(client => client.PutItemAsync(It.Is<PutItemRequest>(request =>
                request.Item["ClaimOwner"].S == owner.ToString("N")
                && request.Item["Ttl"].N == Now.AddSeconds(150).ToUnixTimeSeconds().ToString()
                && request.ConditionExpression.Contains("Ttl <= :now")
                && request.ExpressionAttributeValues[":owner"].S == owner.ToString("N")), token))
                .ReturnsAsync(new PutItemResponse())
                .ThrowsAsync(conflict);
            db.Setup(client => client.DeleteItemAsync(It.Is<DeleteItemRequest>(request =>
                request.ConditionExpression == "ClaimOwner = :owner"
                && request.ExpressionAttributeValues[":owner"].S == owner.ToString("N")), token))
                .ThrowsAsync(conflict);
            var clock = new FixedClock(Now);
            var repository = CreateRepository(db.Object, clock);

            // Act
            var accepted = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Claim, null, claim, token);
            var denied = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Claim, null, claim, token);
            var staleRelease = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Release, null, claim, token);

            // Assert
            Assert.Equal(CacheOperationOutcome.Ok, accepted.Outcome);
            Assert.Equal(CacheOperationOutcome.Conflict, denied.Outcome);
            Assert.Equal(CacheOperationOutcome.Ok, staleRelease.Outcome);
        }

        [Fact]
        public async Task AnotherVersionIsCachedUnderAnotherKey()
        {
            // Arrange
            var matchId = Guid.NewGuid();
            var keys = new List<string>();
            var db = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            db.Setup(client => client.GetItemAsync(It.IsAny<GetItemRequest>(), It.IsAny<CancellationToken>()))
                .Callback<GetItemRequest, CancellationToken>((request, _) => keys.Add(request.Key["SK"].S))
                .ReturnsAsync(new GetItemResponse());
            var repository = CreateRepository(db.Object, new FixedClock(Now));

            // Act
            var first = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(
                AnalysisCommands.Get, null, new DistAnalysisCommand(matchId, Version), CancellationToken.None);
            var second = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(
                AnalysisCommands.Get, null, new DistAnalysisCommand(matchId, Version + "-2"), CancellationToken.None);

            // Assert
            Assert.Equal(CacheOperationOutcome.Missing, first.Outcome);
            Assert.Equal(CacheOperationOutcome.Missing, second.Outcome);
            Assert.NotEqual(keys[0], keys[1]);
        }

        [Theory]
        [InlineData(false, Version, "AQID")]
        [InlineData(true, "", "AQID")]
        [InlineData(true, Version, null)]
        [InlineData(true, Version, "not base64!")]
        public async Task AnInvalidPutIsRejectedWithoutWriting(bool hasMatchId, string version, string? data)
        {
            // Arrange
            var db = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            var repository = CreateRepository(db.Object, new FixedClock(Now));
            var matchId = hasMatchId ? Guid.NewGuid() : Guid.Empty;
            var command = new DistAnalysisCommand(matchId, version, data);

            // Act
            var result = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Put, null, command, CancellationToken.None);

            // Assert
            Assert.Equal(CacheOperationOutcome.Invalid, result.Outcome);
        }

        [Fact]
        public async Task AnAnalysisAboveTheItemLimitIsRejected()
        {
            // Arrange
            var db = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            var repository = CreateRepository(db.Object, new FixedClock(Now));
            var data = Convert.ToBase64String(new byte[AnalysisCacheRepository.MaxDataBytes + 1]);
            var command = new DistAnalysisCommand(Guid.NewGuid(), Version, data);

            // Act
            var result = await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(AnalysisCommands.Put, null, command, CancellationToken.None);

            // Assert
            Assert.Equal(CacheOperationOutcome.Invalid, result.Outcome);
        }

        private static AnalysisCacheRepository CreateRepository(IAmazonDynamoDB db, TimeProvider clock)
        {
            var options = Options.Create(new DynamoDbOptions { DYNAMODB_CACHE_TABLENAME = "GammonXCache" });
            return new AnalysisCacheRepository(db, options, clock);
        }

        private sealed class FixedClock(DateTimeOffset now) : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = now;

            public override DateTimeOffset GetUtcNow()
            {
                return Now;
            }
        }
    }
}
