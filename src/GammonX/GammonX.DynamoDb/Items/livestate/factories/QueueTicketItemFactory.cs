using Amazon.DynamoDBv2.Model;

using GammonX.Models.Enums;

using GammonX.Models.Helpers;

using System.Globalization;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Items;

/// <summary>Maps QueueTicket records to and from DynamoDB attributes.</summary>
public sealed class QueueTicketItemFactory() : LiveStateItemFactory<QueueTicketItem>("TICKET#{0:N}", "TICKET", "TICKET")
{
    /// <inheritdoc />
    public override string GSI1PKFormat => "QUEUE#{0}#{1}#{2}";
    /// <inheritdoc />
    public override string GSI1SKFormat => "{0:D19}#{1:N}";
    /// <inheritdoc />
    public override string GSI1SKPrefix => string.Empty;

    /// <inheritdoc />
    protected override void Write(QueueTicketItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.TicketId)] = new(item.TicketId.ToString("D"));
        attributes[nameof(item.PlayerId)] = new(item.PlayerId.ToString("D"));
        attributes[nameof(item.Variant)] = new() { N = ((int)item.Variant).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.Mode)] = new() { N = ((int)item.Mode).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.Type)] = new() { N = ((int)item.Type).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.EnqueuedAt)] = new(DateTimeHelper.FormatUtc(item.EnqueuedAt.UtcDateTime));
        attributes[nameof(item.LastSeenAt)] = new(DateTimeHelper.FormatUtc(item.LastSeenAt.UtcDateTime));
        attributes[nameof(item.Rating)] = new() { N = item.Rating.ToString(CultureInfo.InvariantCulture) };
        if (item.LastPollAt is { } poll)
        {
            attributes[nameof(item.LastPollAt)] = new(DateTimeHelper.FormatUtc(poll.UtcDateTime));
        }
        attributes[nameof(item.RequestedBotLevel)] = new() { N = ((int)item.RequestedBotLevel).ToString(CultureInfo.InvariantCulture) };
        if (item.MatchId is { } matchId)
        {
            attributes[nameof(item.MatchId)] = new(matchId.ToString("D"));
        }
    }

    /// <inheritdoc />
    public override QueueTicketItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(QueueTicketItem.TicketId)].S),
            Guid.Parse(attributes[nameof(QueueTicketItem.PlayerId)].S),
            (MatchVariant)int.Parse(attributes[nameof(QueueTicketItem.Variant)].N, CultureInfo.InvariantCulture),
            (MatchModus)int.Parse(attributes[nameof(QueueTicketItem.Mode)].N, CultureInfo.InvariantCulture),
            (MatchType)int.Parse(attributes[nameof(QueueTicketItem.Type)].N, CultureInfo.InvariantCulture),
            DateTimeHelper.ParseUtc(attributes[nameof(QueueTicketItem.EnqueuedAt)].S),
            DateTimeHelper.ParseUtc(attributes[nameof(QueueTicketItem.LastSeenAt)].S),
            double.Parse(attributes[nameof(QueueTicketItem.Rating)].N, CultureInfo.InvariantCulture),
            attributes.TryGetValue(nameof(QueueTicketItem.MatchId), out var matchId) ? Guid.Parse(matchId.S) : null)
        {
            LastPollAt = attributes.TryGetValue(nameof(QueueTicketItem.LastPollAt), out var poll) ? DateTimeHelper.ParseUtc(poll.S) : null,
            RequestedBotLevel = attributes.TryGetValue(nameof(QueueTicketItem.RequestedBotLevel), out var level)
                ? (BotLevel)int.Parse(level.N, CultureInfo.InvariantCulture) : BotLevel.Unknown
        };
    }
}
