using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;
using Amazon.DynamoDBv2.Model;
using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;
using GammonX.Lambda.Handlers;
using GammonX.Lambda.Services;
using GammonX.Models.Contracts;
using GammonX.Models.History;

using Microsoft.Extensions.DependencyInjection;

using Moq;

using Newtonsoft.Json;

using Xunit;

namespace GammonX.Lambda.Tests.Sqs
{
	public class PlayerStatsUpdatedLambdaHandlerTests
	{
		[Fact]
		public async Task OnPlayerStatsUpdatedUsesPlayerIdAndAccumulatesExistingMatches()
		{
			var playerId = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
			var existingMatchId = Guid.NewGuid();
			var newMatchId = Guid.NewGuid();
			var existingMatch = new MatchItem
			{
				Id = existingMatchId,
				PlayerId = playerId,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Result = Models.Enums.MatchResult.Won,
				Length = 3,
				Duration = TimeSpan.FromMinutes(30),
				AvgDuration = TimeSpan.FromMinutes(10),
				EndedAt = DateTime.UtcNow.AddDays(-1)
			};
			var matchHistory = await File.ReadAllTextAsync(
				Path.Combine("Data", "TavliMatchHistory.txt"),
				TestContext.Current.CancellationToken);

			var newMatch = new MatchRecordContract
			{
				Id = newMatchId,
				PlayerId = playerId,
				Result = Models.Enums.MatchResult.Won,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Format = Models.Enums.HistoryFormat.MAT,
				MatchHistory = matchHistory,
				Games = Array.Empty<GameRecordContract>()
			};

			var persistedNewMatch = new MatchItem
			{
				Id = newMatchId,
				PlayerId = playerId,
				Variant = newMatch.Variant,
				Modus = newMatch.Modus,
				Type = newMatch.Type,
				Result = newMatch.Result,
				Length = 3,
				Duration = TimeSpan.FromMinutes(20),
				AvgDuration = TimeSpan.FromMinutes(7),
				EndedAt = DateTime.UtcNow
			};

			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(new[] { existingMatch, persistedNewMatch });


			repository
				.Setup(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()))
				.Returns(Task.CompletedTask);

			var handler = new PlayerStatsUpdatedHandler(repository.Object);
			var context = new TestLambdaContext { Logger = new TestLambdaLogger() };
			var @event = new SQSEvent
			{
				Records = new List<SQSEvent.SQSMessage>
				{
					new()
					{
						MessageId = Guid.NewGuid().ToString(),
						Body = JsonConvert.SerializeObject(newMatch)
					}
				}
			};

			await handler.HandleAsync(@event, context);

			repository.Verify(
				repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"),
				Times.Once);

			repository.Verify(
				writer => writer.TransactPutAsync(It.Is<IEnumerable<DynamoDbPutOperation>>(operations => operations.Count() == 1)),
				Times.Once);
		}

		[Fact]
		public async Task OnPlayerStatsUpdatedStopsAfterMalformedMessageToPreserveFifoOrder()
		{
			var playerId = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
			var matchHistory = await File.ReadAllTextAsync(
				Path.Combine("Data", "TavliMatchHistory.txt"),
				TestContext.Current.CancellationToken);
			var validMatch = new MatchRecordContract
			{
				Id = Guid.NewGuid(),
				PlayerId = playerId,
				Result = Models.Enums.MatchResult.Won,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Format = Models.Enums.HistoryFormat.MAT,
				MatchHistory = matchHistory,
				Games = Array.Empty<GameRecordContract>()
			};

			var persistedMatch = new MatchItem
			{
				Id = validMatch.Id,
				PlayerId = playerId,
				Variant = validMatch.Variant,
				Modus = validMatch.Modus,
				Type = validMatch.Type,
				Result = validMatch.Result,
				EndedAt = DateTime.UtcNow
			};

			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(new[] { persistedMatch });

			repository
				.Setup(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()))
				.Returns(Task.CompletedTask);

			var validMessageId = Guid.NewGuid().ToString();
			var invalidMessageId = Guid.NewGuid().ToString();
			var deferredMessageId = Guid.NewGuid().ToString();
			var logger = new TestLambdaLogger();
			var handler = new PlayerStatsUpdatedHandler(repository.Object);
			var @event = new SQSEvent
			{
				Records = new List<SQSEvent.SQSMessage>
				{
					new() { MessageId = validMessageId, Body = JsonConvert.SerializeObject(validMatch) },
					new() { MessageId = invalidMessageId, Body = "{" },
					new() { MessageId = deferredMessageId, Body = JsonConvert.SerializeObject(validMatch) }
				}
			};

			var response = await handler.HandleAsync(@event, new TestLambdaContext { Logger = logger });

			Assert.Contains($"Processing message with id '{validMessageId}'", logger.Buffer.ToString());
			Assert.Contains($"Processed stat update for player with id '{playerId}'", logger.Buffer.ToString());
			Assert.Contains(invalidMessageId, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
			Assert.Contains(deferredMessageId, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
			Assert.DoesNotContain(validMessageId, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
			Assert.DoesNotContain($"Processing message with id '{deferredMessageId}'", logger.Buffer.ToString());
			repository.Verify(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()), Times.Once);
		}

		[Fact]
		public async Task OnPlayerStatsUpdatedUsesStronglyConsistentSourceWhenGsiIsStale()
		{
			var playerId = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
			var matchId = Guid.NewGuid();
			var matchHistory = await File.ReadAllTextAsync(
				Path.Combine("Data", "TavliMatchHistory.txt"),
				TestContext.Current.CancellationToken);
			var record = new MatchRecordContract
			{
				Id = matchId,
				PlayerId = playerId,
				Result = Models.Enums.MatchResult.Won,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Format = Models.Enums.HistoryFormat.MAT,
				MatchHistory = matchHistory,
				Games = Array.Empty<GameRecordContract>()
			};
			var sourceMatch = CreatePersistedMatch(record, DateTime.UtcNow.AddMinutes(-1));

			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(Array.Empty<MatchItem>());
			repository
				.Setup(reader => reader.GetItemsConsistentlyAsync<MatchItem>(matchId, "DETAILS#"))
				.ReturnsAsync(new[] { sourceMatch });

			repository
				.Setup(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()))
				.Returns(Task.CompletedTask);

			var response = await new PlayerStatsUpdatedHandler(repository.Object).HandleAsync(
				CreateEvent(record),
				new TestLambdaContext { Logger = new TestLambdaLogger() });

			Assert.Empty(response.BatchItemFailures);
			repository.Verify(
				reader => reader.GetItemsConsistentlyAsync<MatchItem>(matchId, "DETAILS#"),
				Times.Once);
			repository.Verify(
				writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()),
				Times.Once);
		}

		[Fact]
		public async Task OnPlayerStatsUpdatedUsesQueuedMatchWhenGsiAndBaseTableMiss()
		{
			var playerId = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
			var record = new MatchRecordContract
			{
				Id = Guid.NewGuid(),
				PlayerId = playerId,
				Result = Models.Enums.MatchResult.Won,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Format = Models.Enums.HistoryFormat.MAT,
				MatchHistory = await File.ReadAllTextAsync(
					Path.Combine("Data", "TavliMatchHistory.txt"),
					TestContext.Current.CancellationToken),
				Games = Array.Empty<GameRecordContract>()
			};

			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(Array.Empty<MatchItem>());
			repository
				.Setup(reader => reader.GetItemsConsistentlyAsync<MatchItem>(record.Id, "DETAILS#"))
				.ReturnsAsync(Array.Empty<MatchItem>());

			repository
				.Setup(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()))
				.Returns(Task.CompletedTask);

			var response = await new PlayerStatsUpdatedHandler(repository.Object).HandleAsync(
				CreateEvent(record),
				new TestLambdaContext { Logger = new TestLambdaLogger() });

			Assert.Empty(response.BatchItemFailures);
			repository.Verify(
				reader => reader.GetItemsConsistentlyAsync<MatchItem>(record.Id, "DETAILS#"),
				Times.Once);
			repository.Verify(
				writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()),
				Times.Once);
		}

		[Fact]
		public async Task OnPlayerStatsUpdatedRetriesWhenPersistedSourceIsMissing()
		{
			var playerId = Guid.NewGuid();
			var record = CreateMatchRecord(playerId, Guid.NewGuid());
			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(Array.Empty<MatchItem>());


			var handler = new PlayerStatsUpdatedHandler(repository.Object);

			var @event = CreateEvent(record);
			var response = await handler.HandleAsync(
				@event,
				new TestLambdaContext { Logger = new TestLambdaLogger() });

			repository.Verify(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()), Times.Never);
			Assert.Contains(@event.Records[0].MessageId, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
		}

		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		public async Task OnPlayerStatsUpdatedSkipsStaleOrDuplicateSourceAfterConditionalConflict(int existingSourceOffsetMinutes)
		{
			var playerId = Guid.NewGuid();
			var record = CreateMatchRecord(playerId, Guid.NewGuid());
			var sourceEndedAt = DateTime.UtcNow.AddMinutes(-1);
			var sourceMatch = CreatePersistedMatch(record, sourceEndedAt);

			var repository = new Mock<IDynamoDbRepository>();
			repository
				.Setup(repo => repo.GetItemsByGSIPKAsync<MatchItem>(playerId, "MATCH#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(new[] { sourceMatch });
			repository
				.Setup(repo => repo.GetItemsConsistentlyAsync<PlayerStatsItem>(playerId, "STATS#Tavli#SevenPointGame#Normal"))
				.ReturnsAsync(new[]
				{
					new PlayerStatsItem
					{
						PlayerId = playerId,
						Variant = record.Variant,
						Modus = record.Modus,
						Type = record.Type,
						SourceMatchEndedAt = sourceEndedAt.AddMinutes(existingSourceOffsetMinutes)
					}
				});

			repository
				.Setup(writer => writer.TransactPutAsync(It.IsAny<IEnumerable<DynamoDbPutOperation>>()))
				.ThrowsAsync(new TransactionCanceledException("stale stats update"));

			var handler = new PlayerStatsUpdatedHandler(repository.Object);

			await handler.HandleAsync(
				CreateEvent(record),
				new TestLambdaContext { Logger = new TestLambdaLogger() });
		}

		private static MatchRecordContract CreateMatchRecord(Guid playerId, Guid matchId)
		{
			return new MatchRecordContract
			{
				Id = matchId,
				PlayerId = playerId,
				Result = Models.Enums.MatchResult.Won,
				Variant = Models.Enums.MatchVariant.Tavli,
				Modus = Models.Enums.MatchModus.Normal,
				Type = Models.Enums.MatchType.SevenPointGame,
				Format = Models.Enums.HistoryFormat.MAT,
				Games = Array.Empty<GameRecordContract>()
			};
		}

		private static MatchItem CreatePersistedMatch(MatchRecordContract record, DateTime endedAt)
		{
			return new MatchItem
			{
				Id = record.Id,
				PlayerId = record.PlayerId,
				Variant = record.Variant,
				Modus = record.Modus,
				Type = record.Type,
				Result = record.Result,
				EndedAt = endedAt
			};
		}

		private static SQSEvent CreateEvent(MatchRecordContract record)
		{
			return new SQSEvent
			{
				Records = new List<SQSEvent.SQSMessage>
				{
					new() { MessageId = Guid.NewGuid().ToString(), Body = JsonConvert.SerializeObject(record) }
				}
			};
		}
	}
}
