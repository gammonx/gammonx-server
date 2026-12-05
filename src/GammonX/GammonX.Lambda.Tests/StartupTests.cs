using Amazon.DynamoDBv2;

using GammonX.DynamoDb;

using Microsoft.Extensions.DependencyInjection;

using Moq;

using Xunit;

namespace GammonX.Lambda.Tests
{
    public class StartupTests
    {
        [Fact]
        public async Task TablesAreNotInitializedAgainstAws()
        {
            // Arrange
            var client = new Mock<IAmazonDynamoDB>(MockBehavior.Strict);
            var services = new ServiceCollection();
            services.Configure<DynamoDbOptions>(options =>
            {
                options.REGION = "eu-central-1";
                options.DYNAMODB_TABLENAME = "GammonX";
            });
            services.AddSingleton(client.Object);
            using var provider = services.BuildServiceProvider();

            // Act
            await Startup.ConfigureDynamoDbTableAsync(provider);

            // Assert
            client.VerifyNoOtherCalls();
        }
    }
}
