using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Lambda;
using GammonX.Lambda.Services;
using GammonX.Models.Contracts;
using GammonX.Models.History;

using Microsoft.Extensions.DependencyInjection;

using Newtonsoft.Json;

using Xunit;

namespace GammonX.Integration.Tests.Lambda.Sqs
{
    public  class PlayerRatingUpdatedLambdaHandlerTests
    {
        [Fact]
        public async Task OnPlayerRatingUpdatedEventTest()
        {
            var parser = HistoryParserFactory.Create<IGameHistoryParser>(Models.Enums.HistoryFormat.MAT);

            // player ids must match with the game history
            var player1Id = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
            var player2Id = Guid.Parse("e51f307e-3bf6-4408-b4b7-5fabd41b57b8");

            // GAME 1 :: PORTES
            var portesGameId = Guid.Parse("c57e0961-02e7-4aac-857f-565e9d78db09");
            var portesPath = Path.Combine("Data", "PortesGameHistory.txt");
            var portesGameHistory = await File.ReadAllTextAsync(portesPath, TestContext.Current.CancellationToken);
            var parsedPortesHistory = parser.ParseGame(portesGameHistory);
            Assert.NotNull(parsedPortesHistory);
            var wonPortesGame = new GameRecordContract()
            {
                Id = portesGameId,
                PlayerId = player1Id,
                Result = Models.Enums.GameResult.Gammon,
                DoublingCubeValue = null,
                PipesLeft = 0,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = portesGameHistory
            };
            var lostPortesGame = new GameRecordContract()
            {
                Id = portesGameId,
                PlayerId = player2Id,
                Result = Models.Enums.GameResult.LostSingle,
                DoublingCubeValue = null,
                PipesLeft = 55,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = portesGameHistory
            };
            // GAME 2 :: PLAKOTO
            var plakotoGameId = Guid.Parse("3cf7ebbe-e0dd-4a2d-baa8-361014efa989");
            var plakotoPath = Path.Combine("Data", "PlakotoGameHistory.txt");
            var plakotoGameHistory = await File.ReadAllTextAsync(plakotoPath, TestContext.Current.CancellationToken);
            var parsedPlakotoHistory = parser.ParseGame(plakotoGameHistory);
            Assert.NotNull(parsedPlakotoHistory);
            var wonPlakotoGame = new GameRecordContract()
            {
                Id = plakotoGameId,
                PlayerId = player1Id,
                Result = Models.Enums.GameResult.Single,
                DoublingCubeValue = null,
                PipesLeft = 0,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = plakotoGameHistory
            };
            var lostPlakotoGame = new GameRecordContract()
            {
                Id = plakotoGameId,
                PlayerId = player2Id,
                Result = Models.Enums.GameResult.LostSingle,
                DoublingCubeValue = null,
                PipesLeft = 55,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = plakotoGameHistory
            };
            // GAME 3 :: FEVGA
            var fevgaGameId = Guid.Parse("48fb1a93-9c2b-4245-803b-8361be6c6838");
            var fevgaPath = Path.Combine("Data", "FevgaGameHistory.txt");
            var fevgaGameHistory = await File.ReadAllTextAsync(fevgaPath, TestContext.Current.CancellationToken);
            var parsedFevgaHistory = parser.ParseGame(fevgaGameHistory);
            Assert.NotNull(parsedFevgaHistory);
            var wonFevgaGame = new GameRecordContract()
            {
                Id = fevgaGameId,
                PlayerId = player1Id,
                Result = Models.Enums.GameResult.Single,
                DoublingCubeValue = null,
                PipesLeft = 0,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = fevgaGameHistory
            };
            var lostFevgaGame = new GameRecordContract()
            {
                Id = fevgaGameId,
                PlayerId = player2Id,
                Result = Models.Enums.GameResult.LostSingle,
                DoublingCubeValue = null,
                PipesLeft = 55,
                Format = Models.Enums.HistoryFormat.MAT,
                GameHistory = fevgaGameHistory
            };


            // MATCH 1 :: TAVLI
            var matchId = Guid.Parse("888a356e-e09f-4a0f-b909-581f1ffb167e");
            var path = Path.Combine("Data", "TavliMatchHistory.txt");
            var matchHistory = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            var wonTavliMatch = new MatchRecordContract()
            {
                Id = matchId,
                PlayerId = player1Id,
                Result = Models.Enums.MatchResult.Won,
                Variant = Models.Enums.MatchVariant.Tavli,
                Modus = Models.Enums.MatchModus.Ranked,
                Type = Models.Enums.MatchType.SevenPointGame,
                BotLevel = Models.Enums.BotLevel.Hard,
                Format = Models.Enums.HistoryFormat.MAT,
                MatchHistory = matchHistory,
                Games = [wonPortesGame, wonPlakotoGame, wonFevgaGame]
            };
            var lostTavliMatch = new MatchRecordContract()
            {
                Id = matchId,
                PlayerId = player2Id,
                Result = Models.Enums.MatchResult.Lost,
                Variant = Models.Enums.MatchVariant.Tavli,
                Modus = Models.Enums.MatchModus.Ranked,
                Type = Models.Enums.MatchType.SevenPointGame,
                BotLevel = Models.Enums.BotLevel.Hard,
                Format = Models.Enums.HistoryFormat.MAT,
                MatchHistory = matchHistory,
                Games = [lostPortesGame, lostPlakotoGame, lostFevgaGame]
            };

            var work = new RatingUpdateWorkContract { Records = [wonTavliMatch, lostTavliMatch] };
            var messageId = Guid.NewGuid().ToString();

            var sqsEvent = new SQSEvent
            {
                Records = new List<SQSEvent.SQSMessage>
                {
                    new SQSEvent.SQSMessage
                    {
                        Body = JsonConvert.SerializeObject(work),
                        MessageId = messageId,
                    }
                }
            };

            var logger = new TestLambdaLogger();
            var context = new TestLambdaContext
            {
                Logger = logger
            };

            var services = Startup.Configure();
            await Startup.ConfigureDynamoDbTableAsync(services);
            var handler = LambdaFunctionFactory.CreateSqsHandler(services, LambdaFunctions.PlayerRatingUpdatedFunc);
            
            var repository = services.GetRequiredService<IDynamoDbRepository>();
            var ratingFactory = ItemFactoryCreator.Create<PlayerRatingItem>();
            var ratingSk = string.Format(ratingFactory.SKFormat, wonTavliMatch.Variant, wonTavliMatch.Type);
            var periodFactory = ItemFactoryCreator.Create<RatingPeriodItem>();
            var periodSk = string.Format(
                periodFactory.SKFormat,
                wonTavliMatch.Variant,
                wonTavliMatch.Type,
                wonTavliMatch.Modus,
                matchId);
            
            await repository.DeleteAsync<PlayerRatingItem>(player1Id, ratingSk);
            await repository.DeleteAsync<PlayerRatingItem>(player2Id, ratingSk);
            await repository.DeleteAsync<RatingPeriodItem>(player1Id, periodSk);
            await repository.DeleteAsync<RatingPeriodItem>(player2Id, periodSk);

            await handler.HandleAsync(sqsEvent, context);

            Assert.Contains($"Processing message with id '{messageId}'", logger.Buffer.ToString());
            Assert.Contains($"Processed rating update for players '{player1Id}' and '{player2Id}'", logger.Buffer.ToString());

            var winnerRating = Assert.Single(await repository.GetItemsAsync<PlayerRatingItem>(player1Id, ratingSk));
            var loserRating = Assert.Single(await repository.GetItemsAsync<PlayerRatingItem>(player2Id, ratingSk));

            Assert.Contains(await repository.GetItemsAsync<RatingPeriodItem>(player1Id), period => period.MatchId == matchId);
            Assert.Contains(await repository.GetItemsAsync<RatingPeriodItem>(player2Id), period => period.MatchId == matchId);

            await handler.HandleAsync(sqsEvent, context);

            var duplicateWinnerRating = Assert.Single(await repository.GetItemsAsync<PlayerRatingItem>(player1Id, ratingSk));
            var duplicateLoserRating = Assert.Single(await repository.GetItemsAsync<PlayerRatingItem>(player2Id, ratingSk));

            Assert.Equal(winnerRating.MatchesPlayed, duplicateWinnerRating.MatchesPlayed);
            Assert.Equal(loserRating.MatchesPlayed, duplicateLoserRating.MatchesPlayed);
            Assert.Equal(winnerRating.Rating, duplicateWinnerRating.Rating);
            Assert.Equal(loserRating.Rating, duplicateLoserRating.Rating);
            Assert.Contains($"Skipped duplicate rating update for players '{player1Id}' and '{player2Id}'", logger.Buffer.ToString());
        }
    }
}
