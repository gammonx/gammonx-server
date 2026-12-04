using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Services;

using GammonX.Server.Tests.Stubs;
using GammonX.Server.Tests.Testdata;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Utils
{
    /// <summary>
    /// Provides bot assertions shared by the bot unit tests and the bot integration tests.
    /// </summary>
    internal static class BotAssertions
    {
        /// <summary>
        /// Asserts that the given bot completes one turn for each player on a seeded random standard board.
        /// </summary>
        /// <param name="variant">The match variant to play.</param>
        /// <param name="modus">The expected game modus of the first game.</param>
        /// <param name="seed">The seed used for the random board and the dice.</param>
        /// <param name="botService">The bot service under test.</param>
        /// <returns>A task that completes when both turns were played and asserted.</returns>
        internal static async Task AssertCanPlayRandomStandardBoardAsync(MatchVariant variant, GameModus modus, int seed, IBotService botService)
        {
            // Arrange
            var fields = RandomBoardGenerator.GenerateRandomFields(
                24, 15, 15,
                out var bearOffBlack,
                out var bearOffWhite,
                out var barBlack,
                out var barWhite,
                seed
            );

            var diceFactory = new SeededDiceServiceFactory(seed);
            var gameSessionFactory = new RandomGameSessionBoardFactory(diceFactory, modus, fields, bearOffBlack, bearOffWhite, barBlack, barWhite);
            var matchFactory = new MatchSessionFactory(gameSessionFactory);
            var matchSession = SessionUtils.CreateMatchSessionWithBot(variant, MatchType.CashGame, matchFactory);
            Assert.Equal(WellKnownBotPlayers.ConnectionId, matchSession.Player2.ConnectionId);

            matchSession.Player1.AcceptNextGame();
            matchSession.Player2.AcceptNextGame();

            var botPlayer1Id = matchSession.Player1.Id;
            var botPlayer2Id = matchSession.Player2.Id;

            Assert.Equal(modus, matchSession.GetGameModus());

            // Act and assert: black moves first, then white; blocked turns must still end.
            var gameSession = matchSession.StartMatch(botPlayer2Id);
            Assert.NotNull(gameSession);
            Assert.Equal(GamePhase.WaitingForRoll, gameSession.Phase);
            matchSession.RollDices(botPlayer2Id);
            var nextMoveSeq = await botService.GetNextMovesAsync(matchSession, botPlayer2Id, TestContext.Current.CancellationToken);
            Assert.Equal(nextMoveSeq.Moves.Count != 0, gameSession.CanMove(false));
            var canMove = nextMoveSeq.Moves.Count != 0;

            foreach (var nextMove in nextMoveSeq.Moves)
            {
                canMove = matchSession.MoveCheckers(botPlayer2Id, nextMove.From, nextMove.To);
            }
            Assert.False(canMove);
            Assert.Equal(GamePhase.WaitingForEndTurn, gameSession.Phase);
            matchSession.EndTurn(botPlayer2Id);

            // white checker bot moves second
            matchSession.RollDices(botPlayer1Id);
            nextMoveSeq = await botService.GetNextMovesAsync(matchSession, botPlayer1Id, TestContext.Current.CancellationToken);
            Assert.Equal(nextMoveSeq.Moves.Count != 0, gameSession.CanMove(true));
            canMove = nextMoveSeq.Moves.Count != 0;

            foreach (var nextMove in nextMoveSeq.Moves)
            {
                canMove = matchSession.MoveCheckers(botPlayer1Id, nextMove.From, nextMove.To);
            }
            Assert.False(canMove);
            Assert.Equal(GamePhase.WaitingForEndTurn, gameSession.Phase);
            matchSession.EndTurn(botPlayer1Id);
        }
    }
}
