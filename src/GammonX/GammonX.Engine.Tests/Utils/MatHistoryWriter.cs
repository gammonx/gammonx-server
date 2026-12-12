using GammonX.Engine.Models;

using GammonX.Models.Enums;

using System.Text;

namespace GammonX.Engine.Tests.Utils;

/// <summary>
/// Writes a board history in the MAT game format of the game server (<c>GameHistoryImpl.ToString</c>).
/// </summary>
internal static class MatHistoryWriter
{
    public static string WriteGame(IBoardModel board, Guid gameId, Guid whitePlayer, Guid blackPlayer, Guid winner, int points)
    {
        var builder = new StringBuilder();
        builder.AppendLine($";[Game '{gameId}']");
        builder.AppendLine($";[Player 1 White Checkers '{whitePlayer}']");
        builder.AppendLine($";[Player 2 Black Checkers '{blackPlayer}']");
        builder.AppendLine($";[Game Modus '{board.Modus}']");
        builder.AppendLine($";[Winner '{winner}']");
        builder.AppendLine($";[Points '{points}']");

        // the history is a stack, so the oldest event comes last
        foreach (var historyEvent in board.History.Events.Reverse())
        {
            builder.AppendLine(historyEvent.ToString());
        }

        return builder.ToString();
    }

    public static string WriteGame(GameModus modus, Guid gameId, Guid whitePlayer, Guid blackPlayer, params string[] events)
    {
        var builder = new StringBuilder();
        builder.AppendLine($";[Game '{gameId}']");
        builder.AppendLine($";[Player 1 White Checkers '{whitePlayer}']");
        builder.AppendLine($";[Player 2 Black Checkers '{blackPlayer}']");
        builder.AppendLine($";[Game Modus '{modus}']");
        builder.AppendLine($";[Winner '{whitePlayer}']");
        builder.AppendLine(";[Points '1']");

        foreach (var historyEvent in events)
        {
            builder.AppendLine(historyEvent);
        }

        return builder.ToString();
    }
}
