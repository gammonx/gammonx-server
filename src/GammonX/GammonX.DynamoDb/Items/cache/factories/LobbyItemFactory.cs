using Amazon.DynamoDBv2.Model;

using GammonX.Models.Enums;

using GammonX.Models.Helpers;

using System.Globalization;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps Lobby records to and from DynamoDB attributes.
/// </summary>
public sealed class LobbyItemFactory() : DistCacheItemFactory<LobbyItem>(
    CacheKeyFactory.MatchPartitionFormat,
    CacheKeyFactory.LobbySortKey,
    CacheKeyFactory.LobbySortKey)
{
    /// <inheritdoc />

    public override string GSI1PKFormat => CacheKeyFactory.LobbyExpiryPartitionFormat;

    /// <inheritdoc />
    public override string GSI1SKFormat => CacheKeyFactory.TimeIndexSortFormat;

    /// <inheritdoc />
    public override string GSI1SKPrefix => string.Empty;

    /// <inheritdoc />
    protected override void Write(LobbyItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.MatchId)] = new(item.MatchId.ToString("D"));
        attributes[nameof(item.FirstPlayerId)] = new(item.FirstPlayerId.ToString("D"));
        if (item.SecondPlayerId is { } secondPlayerId)
        {
            attributes[nameof(item.SecondPlayerId)] = new(secondPlayerId.ToString("D"));
        }
        attributes[nameof(item.Variant)] = new() { N = ((int)item.Variant).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.Mode)] = new() { N = ((int)item.Mode).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.Type)] = new() { N = ((int)item.Type).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.BotLevel)] = new() { N = ((int)item.BotLevel).ToString(CultureInfo.InvariantCulture) };
        attributes[nameof(item.ExpiresAt)] = new(DateTimeHelper.FormatUtc(item.ExpiresAt.UtcDateTime));
    }

    /// <inheritdoc />
    public override LobbyItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(LobbyItem.MatchId)].S),
            Guid.Parse(attributes[nameof(LobbyItem.FirstPlayerId)].S),
            attributes.TryGetValue(nameof(LobbyItem.SecondPlayerId), out var secondPlayerId) ? Guid.Parse(secondPlayerId.S) : null,
            (MatchVariant)int.Parse(attributes[nameof(LobbyItem.Variant)].N, CultureInfo.InvariantCulture),
            (MatchModus)int.Parse(attributes[nameof(LobbyItem.Mode)].N, CultureInfo.InvariantCulture),
            (MatchType)int.Parse(attributes[nameof(LobbyItem.Type)].N, CultureInfo.InvariantCulture),
            (BotLevel)int.Parse(attributes[nameof(LobbyItem.BotLevel)].N, CultureInfo.InvariantCulture),
            DateTimeHelper.ParseUtc(attributes[nameof(LobbyItem.ExpiresAt)].S));
    }
}
