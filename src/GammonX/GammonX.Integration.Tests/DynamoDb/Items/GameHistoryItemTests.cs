using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Integration.Tests.DynamoDb;

using GammonX.Models.Enums;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Integration.Tests.DynamoDb.Items
{
    public class GameHistoryItemTests
    {
        private readonly IDynamoDbRepository _repo;

        public GameHistoryItemTests()
        {
            var serviceProvider = DynamoDbProvider.Configure();
            Assert.NotNull(serviceProvider);
            _repo = serviceProvider.GetRequiredService<IDynamoDbRepository>();
            Assert.NotNull(_repo);
        }

        [Fact]
        public async Task CreateSearchUpdateDeleteGameHistory()
        {
            var gameId = Guid.NewGuid();
            var historyItem = ItemFactory.CreateGameHistory(gameId);
            // create
            await _repo.SaveAsync(historyItem);
            // read
            var games = await _repo.GetItemsAsync<GameHistoryItem>(gameId);
            Assert.NotNull(games);
            Assert.Single(games);
            var historyFromRepo = games.First();
            Assert.Equal(ItemTypes.GameHistoryItemType, historyFromRepo.ItemType);
            Assert.Equal($"GAME#{gameId}", historyFromRepo.PK);
            Assert.Equal("HISTORY", historyFromRepo.SK);
            Assert.Equal(HistoryFormat.MAT, historyFromRepo.Format);
            Assert.Equal("empty", historyFromRepo.Data);
            Assert.Equal(gameId, historyFromRepo.GameId);
            // update
            historyFromRepo.Data = "not-empty";
            await _repo.SaveAsync(historyFromRepo);
            games = await _repo.GetItemsAsync<GameHistoryItem>(gameId);
            Assert.NotNull(games);
            Assert.Single(games);
            historyFromRepo = games.First();
            Assert.Equal("not-empty", historyFromRepo.Data);
            // delete
            var deleted = await _repo.DeleteAsync<GameHistoryItem>(gameId, historyFromRepo.SK);
            Assert.True(deleted);
            games = await _repo.GetItemsAsync<GameHistoryItem>(gameId);
            Assert.NotNull(games);
            Assert.Empty(games);
        }
    }
}
