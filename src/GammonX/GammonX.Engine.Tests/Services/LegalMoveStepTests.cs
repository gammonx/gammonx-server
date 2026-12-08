using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Models.Enums;

namespace GammonX.Engine.Tests.Services
{
    public class LegalMoveStepTests
    {
        [Theory]
        [InlineData(GameModus.Backgammon)]
        [InlineData(GameModus.Tavla)]
        [InlineData(GameModus.Portes)]
        [InlineData(GameModus.Plakoto)]
        [InlineData(GameModus.Fevga)]
        public void LegalMovesMatchValidatedMovesAndUndoRestoresThePosition(GameModus modus)
        {
            // Arrange
            var service = BoardServiceFactory.Create(modus);
            var random = new Random(1234 + (int)modus);
            var undoLog = new MoveUndoLog();
            var checkedSequences = 0;

            for (var game = 0; game < 3; game++)
            {
                var board = service.CreateBoard();
                var isWhite = game % 2 == 0;
                for (var ply = 0; ply < 120; ply++, isWhite = !isWhite)
                {
                    service.AddRollEventToHistory(board, isWhite, [1, 1]);
                    var original = board.DeepClone();
                    var historyCount = board.History.Events.Count;
                    int[] rolls = RandomRoll(random);
                    var sequences = service.GetUniqueLegalMoveSequences(board, isWhite, rolls, TestContext.Current.CancellationToken);

                    foreach (var sequence in sequences)
                    {
                        // Act
                        var validated = board.DeepClone();
                        foreach (var move in sequence.Moves)
                        {
                            service.MoveCheckerTo(validated, move.From, move.To, isWhite);
                            service.ApplyLegalMove(board, move.From, move.To, isWhite, undoLog);
                        }

                        var appliedMatches = board.Equals(validated);
                        var historyUntouched = board.History.Events.Count == historyCount;
                        for (var index = 0; index < sequence.Moves.Count; index++)
                        {
                            service.UndoLegalMove(board, undoLog);
                        }

                        // Assert
                        Assert.True(appliedMatches);
                        Assert.True(historyUntouched);
                        Assert.True(board.Equals(original));
                        Assert.Equal(0, undoLog.Count);
                        checkedSequences++;
                    }

                    if (sequences.Length > 0)
                    {
                        foreach (var move in sequences[random.Next(sequences.Length)].Moves)
                        {
                            service.MoveCheckerTo(board, move.From, move.To, isWhite);
                        }
                    }

                    var finished = board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount;
                    if (finished)
                    {
                        break;
                    }
                }
            }

            Assert.True(checkedSequences > 100);
        }

        private static int[] RandomRoll(Random random)
        {
            var die1 = random.Next(1, 7);
            var die2 = random.Next(1, 7);
            return die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
        }
    }
}
