using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps PlayerParticipation records to and from DynamoDB attributes.
/// </summary>
public sealed class PlayerParticipationItemFactory() : DistCacheItemFactory<PlayerParticipationItem>(
    CacheKeyFactory.PlayerPartitionFormat,
    CacheKeyFactory.ParticipationSortKey,
    CacheKeyFactory.ParticipationSortKey)
{
    /// <inheritdoc />
    protected override void Write(PlayerParticipationItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.PlayerId)] = new(item.PlayerId.ToString("D"));
        attributes[nameof(item.TicketId)] = new(item.TicketId.ToString("D"));
        if (item.MatchId is { } matchId)
        {
            attributes[nameof(item.MatchId)] = new(matchId.ToString("D"));
        }
    }

    /// <inheritdoc />
    public override PlayerParticipationItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(PlayerParticipationItem.PlayerId)].S),
            Guid.Parse(attributes[nameof(PlayerParticipationItem.TicketId)].S),
            attributes.TryGetValue(nameof(PlayerParticipationItem.MatchId), out var matchId) ? Guid.Parse(matchId.S) : null);
    }
}
