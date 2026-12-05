using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.Lambda.Services;

using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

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
    }
}
