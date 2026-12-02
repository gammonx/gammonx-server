using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>Records the committed answer to one retriable matchmaking command.</summary>
/// <param name="Id">Request identity.</param>
/// <param name="Fingerprint">Digest binding the operation, actor and arguments.</param>
/// <param name="Result">Serialized original result.</param>
public sealed record LobbyReceipt(Guid Id, string Fingerprint, string Result) : LiveStateItem
{
    /// <inheritdoc />
    public override string PK => $"REQUEST#{Id:N}";

    /// <inheritdoc />
    public override string SK => "RECEIPT";

    /// <inheritdoc />
    public override string ItemType => "LobbyReceipt";
}

internal sealed class LobbyReceiptFactory() : LiveStateItemFactory<LobbyReceipt>("REQUEST#{0:N}", "RECEIPT", "RECEIPT")
{
    protected override void Write(LobbyReceipt item, Dictionary<string, AttributeValue> attributes)
    {
        attributes["Id"] = new(item.Id.ToString("D"));
        attributes["Fingerprint"] = new(item.Fingerprint);
        attributes["Result"] = new(item.Result);
    }

    public override LobbyReceipt CreateItem(Dictionary<string, AttributeValue> attributes)
    {
        return new(Guid.Parse(attributes["Id"].S), attributes["Fingerprint"].S, attributes["Result"].S);
    }
}
