using GammonX.Engine.Services;

using GammonX.Models.Enums;

namespace GammonX.Engine.Tests.Board
{
    public class BoardGeometryTests
    {
        public static IEnumerable<object[]> Players() =>
            new[] { GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Fevga, GameModus.Plakoto }
                .SelectMany(modus => new[] { true, false }.Select(isWhite => new object[] { modus, isWhite }));

        [Theory]
        [MemberData(nameof(Players))]
        public void TablesFollowTheMovementPath(GameModus modus, bool isWhite)
        {
            // Arrange
            var path = Path(modus, isWhite);
            var bearOff = isWhite ? BoardPositions.BearOffWhite : BoardPositions.BearOffBlack;
            var bar = isWhite ? BoardPositions.HomeBarWhite : BoardPositions.HomeBarBlack;

            // Act
            var geometry = BoardServiceFactory.Create(modus).CreateBoard().Geometry.Of(isWhite);

            // Assert
            Assert.Equal(isWhite, geometry.IsWhite);
            for (var position = 0; position < path.Length; position++)
            {
                var index = path[position];
                Assert.Equal(index, geometry.BoardIndex(position));
                Assert.Equal(position, geometry.MovementPosition(index));
                Assert.Equal(24 - position, geometry.BearOffPips(index));
                Assert.Equal(position >= 18, geometry.IsInHome(index));
                Assert.Equal(position < 6, geometry.IsInStart(index));
                Assert.Equal(24 - position, geometry.RecoverRoll(index, bearOff));
                for (var target = position; target < path.Length; target++)
                {
                    Assert.Equal(path[target], geometry.Destination(index, target - position));
                    Assert.Equal(target - position, geometry.RecoverRoll(index, path[target]));
                }
            }

            for (var distance = 1; distance <= 6; distance++)
            {
                Assert.Equal(path[distance - 1], geometry.Destination(bar, distance));
                Assert.Equal(distance, geometry.RecoverRoll(bar, path[distance - 1]));
            }
        }

        [Theory]
        [InlineData(GameModus.Backgammon, true, 20, 6, 26)]
        [InlineData(GameModus.Backgammon, false, 3, 6, -3)]
        [InlineData(GameModus.Fevga, true, 20, 6, 26)]
        [InlineData(GameModus.Fevga, false, 10, 6, 16)]
        [InlineData(GameModus.Fevga, false, 20, 6, 2)]
        [InlineData(GameModus.Plakoto, false, 5, -18, 23)]
        public void DestinationsBeyondTheHomeRangeKeepTheirRawValue(GameModus modus, bool isWhite, int from, int distance, int expected)
        {
            // Arrange
            var geometry = BoardServiceFactory.Create(modus).CreateBoard().Geometry.Of(isWhite);

            // Act
            var to = geometry.Destination(from, distance);

            // Assert
            Assert.Equal(expected, to);
        }

        private static int[] Path(GameModus modus, bool isWhite)
        {
            if (isWhite)
            {
                return Enumerable.Range(0, 24).ToArray();
            }

            return modus == GameModus.Fevga
                ? Enumerable.Range(12, 12).Concat(Enumerable.Range(0, 12)).ToArray()
                : Enumerable.Range(0, 24).Reverse().ToArray();
        }
    }
}
