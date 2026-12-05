using GammonX.DynamoDb.Items;

using GammonX.DynamoDb.Tests.Helper;

using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Tests.Items
{
    public class GameItemTests
    {
        [Fact]
        public void GameItemDoesSupportGlobalSearchIndices()
        {
            var gameItemFactory = ItemFactoryCreator.Create<GameItem>();
            Assert.NotNull(gameItemFactory);
            Assert.Equal("MATCH#{0:D}", gameItemFactory.PKFormat);
            Assert.Equal("GAME#{0:D}#{1}", gameItemFactory.SKFormat);
            Assert.Equal("GAME#", gameItemFactory.SKPrefix);
            Assert.Equal("PLAYER#{0:D}", gameItemFactory.GSI1PKFormat);
            Assert.Equal("GAME#{0}#{1}", gameItemFactory.GSI1SKFormat);
            Assert.Equal("GAME#", gameItemFactory.GSI1SKPrefix);
        }

        [Fact]
        public void GameItemConstructsCorrectPrimaryKeys()
        {
            // use stable ids to verify string formatting
            var gameId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            var playerId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
            var matchId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

            var item = new GameItem
            {
                Id = gameId,
                PlayerId = playerId,
                MatchId = matchId,
                Result = GameResult.LostResign,

            };

            // pk and sk must follow the factory rules
            var factory = ItemFactoryCreator.Create<GameItem>();

            Assert.Equal(string.Format(factory.PKFormat, matchId), item.PK);
            Assert.StartsWith(factory.SKPrefix, item.SK);
            Assert.Equal(string.Format(factory.SKFormat, gameId, "LOST"), item.SK);
        }

        [Fact]
        public void GameItemFactoryRoundTripsDoublingCubeValue()
        {
            var player = ItemFactory.CreatePlayer();
            var match = ItemFactory.CreateMatch(Guid.NewGuid(), player, MatchResult.Won, MatchVariant.Backgammon, MatchModus.Ranked, MatchType.CashGame);
            var game = ItemFactory.CreateGame(Guid.NewGuid(), match, player, GameResult.Single, GameModus.Portes);
            var factory = ItemFactoryCreator.Create<GameItem>();

            game.DoublingCubeValue = 2;
            var attributes = factory.CreateItem(game);
            Assert.Equal("2", attributes["DoublingCubeValue"].N);
            Assert.Null(attributes["DoublingCubeValue"].S);
            Assert.Equal(2, factory.CreateItem(attributes).DoublingCubeValue);

            game.DoublingCubeValue = null;
            attributes = factory.CreateItem(game);
            Assert.True(attributes["DoublingCubeValue"].NULL);
            Assert.Null(factory.CreateItem(attributes).DoublingCubeValue);
        }

        [Fact]
        public void GameItemConstructsCorrectGsiKeys()
        {
            var item = new GameItem
            {
                Id = Guid.NewGuid(),
                PlayerId = Guid.NewGuid(),
                MatchId = Guid.NewGuid(),
                Result = GameResult.Single,
                Modus = GameModus.Portes
            };

            var factory = ItemFactoryCreator.Create<GameItem>();

            // gsi partition key must follow the factory format
            Assert.Equal(
                string.Format(factory.GSI1PKFormat, item.PlayerId),
                item.GSI1PK
            );

            // gsi sort key must follow the factory prefix
            Assert.Equal(
                string.Format(factory.GSI1SKFormat, GameModus.Portes, "WON"),
                item.GSI1SK
            );
        }
    }
}
