namespace GammonX.Server.Tests;

/// <summary>
/// Groups the test classes that host the game server, so they run one after another.
/// </summary>
/// <remarks>
/// With <c>GAME_SERVICE__CACHE_TYPE=DISTRIBUTED</c> every host shares the queues of the cache table, and the
/// matchmaking workers of one host would pair the tickets of tests running in parallel in another host.
/// </remarks>
[CollectionDefinition(Name)]
public sealed class MatchServerCollection
{
    /// <summary>
    /// The collection name referenced by the grouped test classes.
    /// </summary>
    public const string Name = "Match server";
}
