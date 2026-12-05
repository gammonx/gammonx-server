using GammonX.Engine.History;
using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Server.Models;

internal static class BoardEventMapping
{
    internal static BoardEvent Capture(IHistoryEvent entry)
    {
        int[] values = entry.Value.GetValue() switch
        {
            int[] rolls => rolls,
            Tuple<int, int>[] moves => moves.SelectMany(move => new[] { move.Item1, move.Item2 }).ToArray(),
            Tuple<int, int> hit => [hit.Item1],
            CubeAction action => [(int)action],
            _ => throw new InvalidDataException("Unsupported board event.")
        };
        return new(entry.Type, entry.IsWhite, values);
    }

    internal static IHistoryEvent Restore(this BoardEvent entry)
    {
        var (type, isWhite, values) = entry;
        return type switch
        {
            HistoryEventType.Roll => HistoryEventFactory.CreateRollEvent(isWhite, values),
            HistoryEventType.Move => HistoryEventFactory.CreateMoveEvent(isWhite, values.Chunk(2).Select(pair => new MoveModel(pair[0], pair[1])).ToArray()),
            HistoryEventType.Hit => HistoryEventFactory.CreateHitEvent(isWhite, values.Single()),
            HistoryEventType.Cube => HistoryEventFactory.CreateCubeEvent(isWhite, (CubeAction)values.Single()),
            _ => throw new InvalidDataException("Unsupported board event.")
        };
    }
}
