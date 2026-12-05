namespace GammonX.DynamoDb.Tests
{
    public class DynamoDbOptionsTests
    {
        [Theory]
        [InlineData("LOCAL")]
        [InlineData("local")]
        [InlineData("")]
        public void LocalCacheTypeIgnoresTheCacheTable(string cacheType)
        {
            // Arrange
            var options = new DynamoDbOptions
            {
                CACHE_TYPE = cacheType,
                DYNAMODB_TABLENAME = "GammonX",
                DYNAMODB_CACHE_TABLENAME = "GammonX-Cache"
            };

            // Act
            var tables = options.GetTableNames();

            // Assert
            Assert.False(options.IsDistributedCache);
            Assert.Equal("GammonX", tables[DynamoDbTableType.Storage]);
            Assert.Equal(string.Empty, tables[DynamoDbTableType.DistCache]);
        }

        [Fact]
        public void CacheTypeDefaultsToLocal()
        {
            // Arrange
            var options = new DynamoDbOptions { DYNAMODB_CACHE_TABLENAME = "GammonX-Cache" };

            // Act
            var required = options.Required;

            // Assert
            Assert.False(options.IsDistributedCache);
            Assert.False(required);
        }

        [Fact]
        public void DistributedCacheTypeUsesTheCacheTable()
        {
            // Arrange
            var options = new DynamoDbOptions
            {
                CACHE_TYPE = "distributed",
                DYNAMODB_CACHE_TABLENAME = "GammonX-Cache"
            };

            // Act
            var tables = options.GetTableNames();

            // Assert
            Assert.True(options.IsDistributedCache);
            Assert.True(options.Required);
            Assert.Equal("GammonX-Cache", tables[DynamoDbTableType.DistCache]);
        }

        [Fact]
        public void DistributedCacheTypeRequiresACacheTable()
        {
            // Arrange
            var options = new DynamoDbOptions
            {
                CACHE_TYPE = "DISTRIBUTED",
                DYNAMODB_TABLENAME = "GammonX"
            };

            // Act
            var error = Assert.Throws<ArgumentException>(() => options.GetTableNames());

            // Assert
            Assert.Contains("AWS__DYNAMODB_CACHE_TABLENAME", error.Message);
        }

        [Fact]
        public void UnknownCacheTypeIsRejected()
        {
            // Arrange
            var options = new DynamoDbOptions
            {
                CACHE_TYPE = "REDIS",
                DYNAMODB_TABLENAME = "GammonX"
            };

            // Act
            var error = Assert.Throws<ArgumentException>(() => options.GetTableNames());

            // Assert
            Assert.Contains("AWS__CACHE_TYPE", error.Message);
        }
    }
}
