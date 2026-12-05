using GammonX.DynamoDb.Extensions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GammonX.DynamoDb.Tests.Extensions
{
    public class DynamoDbServiceExtensionsTests
    {
        [Fact]
        public void IdenticalNamesAreRejectedBeforeConnecting()
        {
            // Arrange
            var settings = new Dictionary<string, string?>
            {
                ["DYNAMODB_TABLENAME"] = "same",
                ["DYNAMODB_CACHE_TABLENAME"] = "same"
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var services = new ServiceCollection();

            // Act and assert
            Assert.Throws<ArgumentException>(() => services.AddConditionalDynamoDb(configuration));
        }
    }
}
