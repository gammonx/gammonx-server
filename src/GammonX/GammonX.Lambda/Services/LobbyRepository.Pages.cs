using System.Text.Json;

using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Lambda.Services;

internal sealed partial class LobbyRepository
{
    private sealed record PageCursor(string Partition, string? UpperBound, Guid Id, long Ticks);

    private async Task<DistLobbyResult> PageAsync(string operation, DistLobbyCommand command, CancellationToken token)
    {
        var candidates = operation == LobbyCommands.Candidates;
        if (candidates && (command.Queue is not { Mode: MatchModus.Normal or MatchModus.Ranked } queue || !ValidQueue(queue)))
        {
            return new(DistLobbyOutcome.Invalid);
        }
        var partition = candidates
            ? QueueTicketItem.QueuePartition(command.Queue!.Variant, command.Queue.Mode, command.Queue.Type)
            : new MatchLobbyItemFactory().GSI1PKFormat;
        var upper = command.Until.HasValue ? LiveStateItem.IndexUpperBound(command.Until.Value) : null;
        Dictionary<string, AttributeValue>? start = null;
        if (command.Cursor != null)
        {
            try
            {
                var cursor = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(command.Cursor));
                if (cursor == null || cursor.Partition != partition || cursor.UpperBound != upper)
                {
                    return new(DistLobbyOutcome.Invalid);
                }
                var factory = candidates ? new QueueTicketItemFactory().PKFormat : new MatchLobbyItemFactory().PKFormat;
                start = new()
                {
                    ["PK"] = new(string.Format(System.Globalization.CultureInfo.InvariantCulture, factory, cursor.Id)),
                    ["SK"] = new(candidates ? new QueueTicketItemFactory().SKFormat : new MatchLobbyItemFactory().SKFormat),
                    ["GSI1PK"] = new(partition),
                    ["GSI1SK"] = new(FormattableString.Invariant($"{cursor.Ticks:D19}#{cursor.Id:N}"))
                };
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return new(DistLobbyOutcome.Invalid);
            }
        }
        const int pageSize = 32;
        var page = candidates
            ? await repository.QueryIndexPageAsync<QueueTicketItem>(partition, pageSize, upper, start, token)
            : await repository.QueryIndexPageAsync<MatchLobbyItem>(partition, pageSize, upper, start, token);
        string? next = null;
        if (page.LastEvaluatedKey?.Count > 0)
        {
            var parts = page.LastEvaluatedKey["GSI1SK"].S.Split('#');
            var cursor = new PageCursor(partition, upper, Guid.ParseExact(parts[1], "N"),
                long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
            next = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor));
        }
        return candidates
            ? new(DistLobbyOutcome.Ok, Tickets: page.Items.Select(new QueueTicketItemFactory().CreateItem).Select(Ticket).ToArray(), Cursor: next)
            : new(DistLobbyOutcome.Ok, Lobbies: page.Items.Select(new MatchLobbyItemFactory().CreateItem).Select(Lobby).ToArray(), Cursor: next);
    }
}
