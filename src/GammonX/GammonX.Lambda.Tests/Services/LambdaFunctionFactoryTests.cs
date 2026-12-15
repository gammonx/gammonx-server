using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.DynamoDb.Repository;

using GammonX.Lambda.Handlers;
using GammonX.Lambda.Services;

using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

using Moq;

using Xunit;

namespace GammonX.Lambda.Tests.Services
{
    public class LambdaFunctionFactoryTests
    {
        [Fact]
        public void LobbyRouteIsNotFoundWithoutTheDistributedCache()
        {
            // Arrange
            var context = new TestLambdaContext { Logger = new TestLambdaLogger() };
            var request = new APIGatewayProxyRequest
            {
                HttpMethod = "POST",
                Path = $"/lobby/{LobbyCommands.All[0]}"
            };
            using var services = new ServiceCollection().BuildServiceProvider();

            // Act
            var handler = LambdaFunctionFactory.CreateApiHandler(request, services, context);

            // Assert
            Assert.Null(handler);
        }

        [Theory]
        [InlineData("/players/11111111-1111-1111-1111-111111111111/matches", typeof(GetPlayerMatchesHandler))]
        [InlineData("/matches/11111111-1111-1111-1111-111111111111/history", typeof(GetMatchHistoryHandler))]
        public void StorageReadRoutesResolveToTheirHandlers(string path, Type expectedHandler)
        {
            // Arrange
            var context = new TestLambdaContext { Logger = new TestLambdaLogger() };
            var request = new APIGatewayProxyRequest { HttpMethod = "GET", Path = path };
            var repo = new Mock<IDynamoDbRepository>();
            var serviceCollection = new ServiceCollection();
            serviceCollection.AddSingleton(repo.Object);
            serviceCollection.AddKeyedTransient<IApiLambdaHandler, GetPlayerMatchesHandler>(typeof(GetPlayerMatchesHandler));
            serviceCollection.AddKeyedTransient<IApiLambdaHandler, GetMatchHistoryHandler>(typeof(GetMatchHistoryHandler));
            using var services = serviceCollection.BuildServiceProvider();

            // Act
            var handler = LambdaFunctionFactory.CreateApiHandler(request, services, context);

            // Assert
            Assert.IsType(expectedHandler, handler);
            Assert.Equal("11111111-1111-1111-1111-111111111111", request.PathParameters["id"]);
        }

        [Theory]
        [InlineData(AnalysisCommands.Get)]
        [InlineData(AnalysisCommands.Put)]
        [InlineData(AnalysisCommands.Claim)]
        [InlineData(AnalysisCommands.Release)]
        public void AnalysisCacheRoutesResolveToTheAnalysisHandler(string command)
        {
            // Arrange
            var context = new TestLambdaContext { Logger = new TestLambdaLogger() };
            var request = new APIGatewayProxyRequest { HttpMethod = "POST", Path = $"/analysis/{command}" };
            var serviceCollection = new ServiceCollection();
            var repository = new Mock<ICacheRepository>();
            serviceCollection.AddKeyedSingleton<ICacheRepository>(typeof(AnalysisCommands), repository.Object);
            serviceCollection.AddKeyedTransient<IApiLambdaHandler, AnalysisHandler>(typeof(AnalysisHandler));
            using var services = serviceCollection.BuildServiceProvider();

            // Act
            var handler = LambdaFunctionFactory.CreateApiHandler(request, services, context);

            // Assert
            Assert.IsType<AnalysisHandler>(handler);
        }
    }
}
