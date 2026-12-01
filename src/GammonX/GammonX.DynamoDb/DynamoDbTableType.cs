namespace GammonX.DynamoDb;

/// <summary>
/// Logical storage destinations resolved from the AWS table-name configuration.
/// </summary>
public enum DynamoDbTableType
{
    /// <summary>
    /// Completed games, player profiles, statistics and ratings.
    /// </summary>
    Historical,

    /// <summary>
    /// Matchmaking, active sessions and scheduled turn obligations.
    /// </summary>
    LiveState
}
