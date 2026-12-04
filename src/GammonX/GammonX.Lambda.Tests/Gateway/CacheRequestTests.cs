using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.TestUtilities;

using GammonX.Lambda.Handlers;

using GammonX.Models.Contracts;

using Xunit;

namespace GammonX.Lambda.Tests.Gateway
{
    public class CacheRequestTests
    {
        [Theory]
        [InlineData("{", false)]
        [InlineData("{\"id\":\"not-a-guid\"}", false)]
        [InlineData("not base64", true)]
        [InlineData(null, true)]
        public void MalformedBodyIsReadAsMissingCommand(string? body, bool base64)
        {
            // Arrange
            var request = new APIGatewayProxyRequest { Body = body, IsBase64Encoded = base64 };

            // Act
            var command = CacheRequest.Read<DistSessionCommand>(request);

            // Assert
            Assert.Null(command);
        }

        [Fact]
        public void DeadlineLeavesTimeToRespondBeforeTheInvocationEnds()
        {
            // Arrange
            var nearlyOver = new TestLambdaContext { RemainingTime = TimeSpan.FromMilliseconds(500) };
            var plenty = new TestLambdaContext { RemainingTime = TimeSpan.FromMinutes(1) };

            // Act
            using var nearlyOverDeadline = CacheRequest.CreateDeadline(nearlyOver);
            using var plentyDeadline = CacheRequest.CreateDeadline(plenty);

            // Assert
            Assert.True(nearlyOverDeadline.IsCancellationRequested);
            Assert.False(plentyDeadline.IsCancellationRequested);
        }
    }
}
