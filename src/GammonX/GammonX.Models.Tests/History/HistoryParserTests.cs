using GammonX.Models.Enums;
using GammonX.Models.Helpers;
using GammonX.Models.History;
using GammonX.Models.History.MAT;

namespace GammonX.Models.Tests.History
{
    public class HistoryParserTests
    {
        [Fact]
        public void UnknownParserThrowsException()
        {
            Assert.Throws<InvalidOperationException>(() => HistoryParserFactory.Create<IMatchHistoryParser>(HistoryFormat.Unknown));
            Assert.Throws<InvalidOperationException>(() => HistoryParserFactory.Create<IGameHistoryParser>(HistoryFormat.Unknown));
        }

        [Fact]
        public void MATTavliMatchIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IMatchHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "TavliMatchHistory.txt");
            var history = File.ReadAllText(historyPath);

            var match = parser.ParseMatch(history);

            var whitePlayer = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
            var blackPlayer = Guid.Parse("e51f307e-3bf6-4408-b4b7-5fabd41b57b8");

            Assert.NotNull(match);
            Assert.Equal(Guid.Parse("888a356e-e09f-4a0f-b909-581f1ffb167e"), match.Id);
            Assert.Equal("Tavli Normal CashGame", match.Name);
            Assert.Equal(3, match.Games.Count);
            Assert.Equal(whitePlayer, match.Player1Id);
            Assert.Equal(blackPlayer, match.Player2Id);
            Assert.Equal(HistoryFormat.MAT, match.Format);
            Assert.Equal(3, match.Length);
            Assert.Equal(DateTimeHelper.ParseMatUtc("29/11/2025 09:33:37"), match.StartedAt);
            Assert.Equal(DateTimeHelper.ParseMatUtc("29/11/2025 09:33:41"), match.EndedAt);
            Assert.Equal(3, match.PointCount(whitePlayer));
            Assert.Equal(1, match.PointCount(blackPlayer));
            Assert.Equal(11, match.AvgDoubleDiceCount(whitePlayer));
            Assert.Equal(7.6666666666666666666666666666667, match.AvgDoubleDiceCount(blackPlayer));
            Assert.Equal(TimeSpan.FromSeconds(1.3333333333333333333333333333333), match.AvgDuration());
            Assert.Equal(39, match.AvgTurnCount(whitePlayer));
            Assert.Equal(39, match.AvgTurnCount(blackPlayer));
            Assert.Equal(0, match.AvgDoubleOfferCount(whitePlayer));
            Assert.Equal(0, match.AvgDoubleOfferCount(blackPlayer));
        }

        [Fact]
        public void MATPortesGameIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IGameHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "PortesGameHistory.txt");
            var history = File.ReadAllText(historyPath);

            var game = parser.ParseGame(history);

            var whitePlayer = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
            var blackPlayer = Guid.Parse("e51f307e-3bf6-4408-b4b7-5fabd41b57b8");

            var expStartAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:37");
            var expEndedAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:37");

            Assert.NotNull(game);
            Assert.Equal(HistoryFormat.MAT, game.Format);
            Assert.Equal(blackPlayer, game.Winner);
            Assert.Equal(1, game.Points);
            Assert.Equal(expStartAt, game.StartedAt);
            Assert.Equal(expEndedAt, game.EndedAt);
            Assert.Equal(GameModus.Portes, game.Modus);
            Assert.Equal(7, game.DoubleDiceCount(whitePlayer));
            Assert.Equal(4, game.DoubleDiceCount(blackPlayer));
            Assert.Equal(28, game.TurnCount(whitePlayer));
            Assert.Equal(28, game.TurnCount(blackPlayer));
            var duration = expStartAt - expEndedAt;
            Assert.Equal(duration, game.Duration());
        }

        [Fact]
        public void MATPlakotoGameIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IGameHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "PlakotoGameHistory.txt");
            var history = File.ReadAllText(historyPath);

            var game = parser.ParseGame(history);

            var whitePlayer = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
            var blackPlayer = Guid.Parse("e51f307e-3bf6-4408-b4b7-5fabd41b57b8");

            var expStartAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:37");
            var expEndedAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:39");

            Assert.NotNull(game);
            Assert.Equal(HistoryFormat.MAT, game.Format);
            Assert.Equal(whitePlayer, game.Winner);
            Assert.Equal(2, game.Points);
            Assert.Equal(expStartAt, game.StartedAt);
            Assert.Equal(expEndedAt, game.EndedAt);
            Assert.Equal(GameModus.Plakoto, game.Modus);
            Assert.Equal(12, game.DoubleDiceCount(whitePlayer));
            Assert.Equal(12, game.DoubleDiceCount(blackPlayer));
            Assert.Equal(44, game.TurnCount(whitePlayer));
            Assert.Equal(44, game.TurnCount(blackPlayer));
            var duration = expEndedAt - expStartAt;
            Assert.Equal(duration, game.Duration());
        }

        [Fact]
        public void MATFevgaGameIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IGameHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "FevgaGameHistory.txt");
            var history = File.ReadAllText(historyPath);

            var game = parser.ParseGame(history);

            var whitePlayer = Guid.Parse("cf0ab132-2279-43d3-911f-ed139ce5e7ba");
            var blackPlayer = Guid.Parse("e51f307e-3bf6-4408-b4b7-5fabd41b57b8");

            var expStartAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:39");
            var expEndedAt = DateTimeHelper.ParseMatUtc("29/11/2025 09:33:41");

            Assert.NotNull(game);
            Assert.Equal(HistoryFormat.MAT, game.Format);
            Assert.Equal(whitePlayer, game.Winner);
            Assert.Equal(1, game.Points);
            Assert.Equal(expStartAt, game.StartedAt);
            Assert.Equal(expEndedAt, game.EndedAt);
            Assert.Equal(GameModus.Fevga, game.Modus);
            Assert.Equal(14, game.DoubleDiceCount(whitePlayer));
            Assert.Equal(7, game.DoubleDiceCount(blackPlayer));
            Assert.Equal(46, game.TurnCount(whitePlayer));
            Assert.Equal(45, game.TurnCount(blackPlayer));
            var duration = expEndedAt - expStartAt;
            Assert.Equal(duration, game.Duration());
        }

        [Fact]
        public void MATBackgammonGameIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IGameHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "BackgammonGameHistory.txt");
            var history = File.ReadAllText(historyPath);

            var game = parser.ParseGame(history);

            var whitePlayer = Guid.Parse("7b717dc4-11d3-4a9e-b102-d62f23f03af8");
            var blackPlayer = Guid.Parse("9d0bde9e-6d4b-43d9-8889-60ec55095d09");

            var expStartAt = DateTimeHelper.ParseMatUtc("14/06/2026 19:40:35");
            var expEndedAt = DateTimeHelper.ParseMatUtc("14/06/2026 19:40:37");

            Assert.NotNull(game);
            Assert.Equal(HistoryFormat.MAT, game.Format);
            Assert.Equal(whitePlayer, game.Winner);
            Assert.Equal(4, game.Points);
            Assert.Equal(expStartAt, game.StartedAt);
            Assert.Equal(expEndedAt, game.EndedAt);
            Assert.Equal(GameModus.Backgammon, game.Modus);
            var duration = expEndedAt - expStartAt;
            Assert.Equal(duration, game.Duration());

            var cubeEvents = game.Events.OfType<MatCubeEvent>().ToList();
            Assert.Equal(4, cubeEvents.Count);
            Assert.Equal(2, cubeEvents.Count(ce => ce.Action == CubeAction.Offer));
            Assert.Equal(2, cubeEvents.Count(ce => ce.Action == CubeAction.Take));
            Assert.Equal(1, game.DoubleOfferCount(whitePlayer));
            Assert.Equal(1, game.DoubleOfferCount(blackPlayer));
        }

        [Fact]
        public void MATBackgammonMatchIsParsedProperly()
        {
            var parser = HistoryParserFactory.Create<IMatchHistoryParser>(HistoryFormat.MAT);

            var historyPath = Path.Combine("Data", "BackgammonMatchHistory.txt");
            var history = File.ReadAllText(historyPath);

            var match = parser.ParseMatch(history);

            var whitePlayer = Guid.Parse("2f41dca1-8f6c-462a-83ae-4bf545733144");
            var blackPlayer = Guid.Parse("f91201d3-ca26-4835-9516-bd35a218f03a");

            Assert.NotNull(match);
            Assert.Equal(Guid.Parse("47550209-963e-45f4-a3a4-c54ad163559c"), match.Id);
            Assert.Equal("Backgammon Bot SevenPointGame", match.Name);
            Assert.Single(match.Games);
            Assert.Equal(whitePlayer, match.Player1Id);
            Assert.Equal(blackPlayer, match.Player2Id);
            Assert.Equal(HistoryFormat.MAT, match.Format);
            Assert.Equal(1, match.Length);
            Assert.Equal(DateTimeHelper.ParseMatUtc("25/08/2026 07:07:49"), match.StartedAt);
            Assert.Equal(DateTimeHelper.ParseMatUtc("25/08/2026 07:08:25"), match.EndedAt);
            Assert.Equal(8, match.PointCount(whitePlayer));
            Assert.Equal(0, match.PointCount(blackPlayer));
            Assert.Equal(5, match.AvgDoubleDiceCount(whitePlayer));
            Assert.Equal(3, match.AvgDoubleDiceCount(blackPlayer));
            Assert.Equal(TimeSpan.FromSeconds(36), match.AvgDuration());
            Assert.Equal(29, match.AvgTurnCount(whitePlayer));
            Assert.Equal(28, match.AvgTurnCount(blackPlayer));
            Assert.Equal(2, match.AvgDoubleOfferCount(whitePlayer));
            Assert.Equal(1, match.AvgDoubleOfferCount(blackPlayer));
        }

        [Fact]
        public void MATBinaryRoundTripPreservesHistoryText()
        {
            var parser = HistoryParserFactory.Create<MATParser>(HistoryFormat.MAT);
            var gameHistory = File.ReadAllText(Path.Combine("Data", "BackgammonGameHistory.txt"));
            var matchHistory = File.ReadAllText(Path.Combine("Data", "BackgammonMatchHistory.txt"));
            var textWithUnicodeAndMixedLineEndings = "Ä player\r\nWhite Roll 1 2\n";

            Assert.Equal(gameHistory, parser.DecodeBinary(parser.EncodeBinary(gameHistory)));
            Assert.Equal(matchHistory, parser.DecodeBinary(parser.EncodeBinary(matchHistory)));
            Assert.Equal(string.Empty, parser.DecodeBinary(parser.EncodeBinary(string.Empty)));
            Assert.Equal(
                textWithUnicodeAndMixedLineEndings,
                parser.DecodeBinary(parser.EncodeBinary(textWithUnicodeAndMixedLineEndings)));
        }

        [Fact]
        public void MATBinaryDecodeRejectsMalformedAndTruncatedPayloads()
        {
            var parser = HistoryParserFactory.Create<MATParser>(HistoryFormat.MAT);
            var encoded = parser.EncodeBinary("history");
            var truncated = encoded[..^1];

            Assert.Throws<FormatException>(() => parser.DecodeBinary([1, 2, 3]));
            Assert.Throws<FormatException>(() => parser.DecodeBinary(truncated));
        }
    }
}
