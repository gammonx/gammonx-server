using Amazon.DynamoDBv2.Model;

using GammonX.Models.Helpers;

using System.Globalization;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Maps TurnRegistration records to and from DynamoDB attributes.
/// </summary>
public sealed class TurnRegistrationItemFactory() : DistCacheItemFactory<TurnRegistrationItem>(
    CacheKeyFactory.MatchPartitionFormat,
    CacheKeyFactory.TurnSortFormat,
    CacheKeyFactory.TurnPrefix)
{
    /// <inheritdoc />
    public override string GSI1PKFormat => CacheKeyFactory.TurnDuePartitionFormat;

    /// <inheritdoc />
    public override string GSI1SKFormat => CacheKeyFactory.TurnIndexSortFormat;

    /// <inheritdoc />
    public override string GSI1SKPrefix => string.Empty;

    /// <inheritdoc />
    protected override void Write(TurnRegistrationItem item, Dictionary<string, AttributeValue> attributes)
    {
        attributes[nameof(item.MatchId)] = new(item.MatchId.ToString("D"));
        attributes[nameof(item.PlayerId)] = new(item.PlayerId.ToString("D"));
        attributes[nameof(item.Generation)] = new(item.Generation.ToString("D"));
        attributes[nameof(item.Action)] = new(item.Action);
        attributes[nameof(item.WarnAt)] = new(DateTimeHelper.FormatUtc(item.WarnAt.UtcDateTime));
        attributes[nameof(item.ExpiresAt)] = new(DateTimeHelper.FormatUtc(item.ExpiresAt.UtcDateTime));
        attributes[nameof(item.WarningSent)] = new() { BOOL = item.WarningSent };
        if (item.GameId is { } gameId)
        {
            attributes[nameof(item.GameId)] = new(gameId.ToString("D"));
        }
        if (item.TurnNumber is { } turnNumber)
        {
            attributes[nameof(item.TurnNumber)] = new() { N = turnNumber.ToString(CultureInfo.InvariantCulture) };
        }
        if (item.WarningClaimId is { } claimId)
        {
            attributes[nameof(item.WarningClaimId)] = new(claimId.ToString("D"));
        }
        if (item.WarningClaimUntil is { } claimUntil)
        {
            attributes[nameof(item.WarningClaimUntil)] = new(DateTimeHelper.FormatUtc(claimUntil.UtcDateTime));
        }
        if (item.ExpiryClaimId is { } expiryClaim)
        {
            attributes[nameof(item.ExpiryClaimId)] = new(expiryClaim.ToString("D"));
        }
        if (item.ExpiryClaimUntil is { } expiryUntil)
        {
            attributes[nameof(item.ExpiryClaimUntil)] = new(DateTimeHelper.FormatUtc(expiryUntil.UtcDateTime));
        }
    }

    /// <inheritdoc />
    public override TurnRegistrationItem CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes[nameof(TurnRegistrationItem.MatchId)].S),
            Guid.Parse(attributes[nameof(TurnRegistrationItem.PlayerId)].S),
            Guid.Parse(attributes[nameof(TurnRegistrationItem.Generation)].S),
            attributes[nameof(TurnRegistrationItem.Action)].S,
            DateTimeHelper.ParseUtc(attributes[nameof(TurnRegistrationItem.WarnAt)].S),
            DateTimeHelper.ParseUtc(attributes[nameof(TurnRegistrationItem.ExpiresAt)].S),
            attributes[nameof(TurnRegistrationItem.WarningSent)].BOOL == true,
            attributes.TryGetValue(nameof(TurnRegistrationItem.GameId), out var gameId) ? Guid.Parse(gameId.S) : null,
            attributes.TryGetValue(nameof(TurnRegistrationItem.TurnNumber), out var turnNumber) ? int.Parse(turnNumber.N, CultureInfo.InvariantCulture) : null,
            attributes.TryGetValue(nameof(TurnRegistrationItem.WarningClaimId), out var claimId) ? Guid.Parse(claimId.S) : null,
            attributes.TryGetValue(nameof(TurnRegistrationItem.WarningClaimUntil), out var claimUntil) ? DateTimeHelper.ParseUtc(claimUntil.S) : null,
            attributes.TryGetValue(nameof(TurnRegistrationItem.ExpiryClaimId), out var expiryClaim) ? Guid.Parse(expiryClaim.S) : null,
            attributes.TryGetValue(nameof(TurnRegistrationItem.ExpiryClaimUntil), out var expiryUntil) ? DateTimeHelper.ParseUtc(expiryUntil.S) : null);
    }
}
