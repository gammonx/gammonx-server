using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.Lambda;
using GammonX.Lambda.Services;
using GammonX.Models.Contracts;

using Newtonsoft.Json;

using Xunit;

namespace GammonX.Integration.Tests.Lambda.Sqs
{
    public class PlayerCreatedLambdaHandlerTests
    {
        [Fact]
        public async Task OnPlayerStatsUpdatedEventTest()
        {
            var playerId = Guid.NewGuid();
            var userName = "bestInTown";

            var playerRecord = new PlayerRecordContract()
            {
                Id = playerId,
                UserName = userName
            };

            var messageId1 = Guid.NewGuid().ToString();
            var invalidMessageId = Guid.NewGuid().ToString();

            var sqsEvent = new SQSEvent
            {
                Records = new List<SQSEvent.SQSMessage>
                {
                    new SQSEvent.SQSMessage
                    {
                        Body = JsonConvert.SerializeObject(playerRecord),
                        MessageId = messageId1,
                    },
                    new SQSEvent.SQSMessage
                    {
                        Body = "{",
                        MessageId = invalidMessageId,
                    },
                }
            };

            var logger = new TestLambdaLogger();
            var context = new TestLambdaContext
            {
                Logger = logger
            };

            var services = Startup.Configure();
            await Startup.ConfigureDynamoDbTableAsync(services);
            var handler = LambdaFunctionFactory.CreateSqsHandler(services, LambdaFunctions.PlayerCreatedFunc);

            var response = await handler.HandleAsync(sqsEvent, context);
            Assert.Contains($"Processing message with id '{messageId1}'", logger.Buffer.ToString());
            Assert.Contains($"Processed created player with id '{playerId}'", logger.Buffer.ToString());
            Assert.Contains(invalidMessageId, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
            Assert.DoesNotContain(messageId1, response.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        }
    }
}
