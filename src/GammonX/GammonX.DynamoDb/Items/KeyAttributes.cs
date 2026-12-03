namespace GammonX.DynamoDb;

/// <summary>Attribute names in the DynamoDB table and secondary index key schemas.</summary>
internal static class KeyAttributes
{
    internal const string PK = "PK";
    internal const string SK = "SK";
    internal const string GSI1PK = "GSI1PK";
    internal const string GSI1SK = "GSI1SK";
}
