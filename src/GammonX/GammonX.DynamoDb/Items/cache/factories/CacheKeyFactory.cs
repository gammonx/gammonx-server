using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>
/// Builds the persisted DynamoDB keys shared by cache item factories and repository operations.
/// </summary>
/// <remarks>
/// <para>Guid placeholders use the compact <c>N</c> format (32 hexadecimal characters without hyphens).
/// Numeric <c>D19</c> placeholders are zero-padded to 19 digits so their string order matches numeric order.</para>
/// <para>Examples, using <c>00112233-4455-6677-8899-aabbccddeeff</c> as a Guid:</para>
/// <code>
/// Match:                 PK=MATCH#00112233445566778899aabbccddeeff, SK=SESSION
/// Revision 42:           PK=MATCH#00112233445566778899aabbccddeeff, SK=REV#0000000000000000042
/// Snapshot page abc123:  PK=MATCH#00112233445566778899aabbccddeeff, SK=PAGE#abc123
/// Turn registration:     PK=MATCH#00112233445566778899aabbccddeeff, SK=TURN#{playerId:N}
/// Turn presence:         PK=MATCH#00112233445566778899aabbccddeeff, SK=TURN_PRESENCE
/// Lobby:                 PK=MATCH#00112233445566778899aabbccddeeff, SK=LOBBY
/// Player session:        PK=SESSIONPLAYER#00112233445566778899aabbccddeeff, SK={matchId:N}
/// Session count shard:   PK=SESSIONS, SK=COUNT#{shard:D2}
/// Pending result:        PK=SESSION_RESULTS#{shard:D2}, SK={requestId:N}
/// Ticket:                PK=TICKET#00112233445566778899aabbccddeeff, SK=TICKET
/// Participation:         PK=PLAYER#00112233445566778899aabbccddeeff, SK=PARTICIPATION
/// Receipt:               PK=REQUEST#00112233445566778899aabbccddeeff, SK=RECEIPT
/// Match analysis:        PK=ANALYSIS#00112233445566778899aabbccddeeff, SK=VERSION#{sha256(version):X}
/// Time index:            GSI1SK={utcTicks:D19}#{id:N}
/// Turn due index:        GSI1SK={utcTicks:D19}#{matchId:N}#{playerId:N}
/// Queue index partition: GSI1PK=QUEUE#{variant}#{mode}#{type}
/// Lobby expiry partition: GSI1PK=LOBBY_EXPIRY#{shard:D2}
/// Turn due partition:    GSI1PK=TURN_DUE#{shard:D2}
/// </code>
/// <para>Shards are derived from the match or request Guid with <see cref="Shard"/>, so an item stays in the same
/// shard when it is rewritten, and a page cursor that names the Guid also names its shard.</para>
/// <para>The time-index upper bound appends <c>#~</c> to the padded UTC tick value, sorting after
/// every identifier at that tick.</para>
/// </remarks>
internal static class CacheKeyFactory
{
    /// <summary>Format for a player's session partition, such as <c>SESSIONPLAYER#{playerId:N}</c>.</summary>
    private const string SessionPlayerPartitionFormat = "SESSIONPLAYER#{0:N}";

    /// <summary>Format for the match identifier in a player's session sort key, using the compact Guid format.</summary>
    private const string SessionPlayerSortFormat = "{0:N}";

    /// <summary>Partition key containing the session count shards.</summary>
    internal const string SessionCountPartition = "SESSIONS";

    /// <summary>Prefix of the session count shard sort keys, such as <c>COUNT#07</c>.</summary>
    internal const string SessionCountShardPrefix = "COUNT#";

    /// <summary>
    /// Number of session count shards. Concurrent session transactions only contend when they update the same shard.
    /// </summary>
    internal const int SessionCountShards = 16;

    /// <summary>
    /// Number of shards of each due-work partition (<c>TURN_DUE</c>, <c>LOBBY_EXPIRY</c>, and <c>SESSION_RESULTS</c>).
    /// Readers query every shard, so each partition's write rate is spread over this many DynamoDB partitions.
    /// </summary>
    internal const int WorkShards = 16;

    /// <summary>Format for a match partition key, such as <c>MATCH#{matchId:N}</c>.</summary>
    internal const string MatchPartitionFormat = "MATCH#{0:N}";

    /// <summary>Sort key identifying the primary session item in a match partition.</summary>
    internal const string SessionSortKey = "SESSION";

    /// <summary>Prefix shared by all session revision sort keys.</summary>
    internal const string RevisionPrefix = "REV#";

    /// <summary>Format for a revision sort key; the revision is zero-padded to 19 digits, such as <c>REV#0000000000000000042</c>.</summary>
    internal const string RevisionSortFormat = RevisionPrefix + "{0:D19}";

    /// <summary>Prefix shared by all content-addressed snapshot page sort keys.</summary>
    internal const string PagePrefix = "PAGE#";

    /// <summary>Format for a snapshot page sort key, with the page hash after <see cref="PagePrefix"/>.</summary>
    internal const string PageSortFormat = PagePrefix + "{0}";

    /// <summary>Format for a ticket partition key, such as <c>TICKET#{ticketId:N}</c>.</summary>
    internal const string TicketPartitionFormat = "TICKET#{0:N}";

    /// <summary>Sort key identifying a queue ticket item.</summary>
    internal const string TicketSortKey = "TICKET";

    /// <summary>Format for a queue index partition key, with placeholders for queue variant, mode, and type.</summary>
    internal const string QueueIndexPartitionFormat = "QUEUE#{0}#{1}#{2}";

    /// <summary>Format for a time-index sort key: 19-digit UTC ticks followed by a compact Guid identifier.</summary>
    internal const string TimeIndexSortFormat = "{0:D19}#{1:N}";

    /// <summary>Format for an inclusive time-index upper bound, sorting after all identifiers at the supplied UTC tick.</summary>
    internal const string TimeIndexUpperBoundFormat = "{0:D19}#~";

    /// <summary>Sort key identifying a lobby item in a match partition.</summary>
    internal const string LobbySortKey = "LOBBY";

    /// <summary>Format for a lobby expiry index shard, such as <c>LOBBY_EXPIRY#07</c>; lobbies are ordered by expiry time within a shard.</summary>
    internal const string LobbyExpiryPartitionFormat = "LOBBY_EXPIRY#{0:D2}";

    /// <summary>Format for a player's partition key, such as <c>PLAYER#{playerId:N}</c>.</summary>
    internal const string PlayerPartitionFormat = "PLAYER#{0:N}";

    /// <summary>Sort key identifying a player's participation item.</summary>
    internal const string ParticipationSortKey = "PARTICIPATION";

    /// <summary>Format for a request receipt partition key, such as <c>REQUEST#{requestId:N}</c>.</summary>
    internal const string ReceiptPartitionFormat = "REQUEST#{0:N}";

    /// <summary>Sort key identifying a request receipt item.</summary>
    internal const string ReceiptSortKey = "RECEIPT";

    /// <summary>Format for a match analysis partition key, such as <c>ANALYSIS#{matchId:N}</c>.</summary>
    internal const string AnalysisPartitionFormat = "ANALYSIS#{0:N}";

    /// <summary>Format for a match analysis sort key, followed by the SHA-256 hash of the analysis version in hexadecimal.</summary>
    internal const string AnalysisVersionSortFormat = "VERSION#{0}";

    /// <summary>Prefix shared by player turn-registration sort keys.</summary>
    internal const string TurnPrefix = "TURN#";

    /// <summary>Format for a turn-registration sort key, followed by the compact player Guid.</summary>
    internal const string TurnSortFormat = TurnPrefix + "{0:N}";

    /// <summary>Sort key identifying the turn-presence item in a match partition.</summary>
    internal const string TurnPresenceSortKey = "TURN_PRESENCE";

    /// <summary>Format for a turn due index shard, such as <c>TURN_DUE#07</c>; registrations are ordered by due time within a shard.</summary>
    internal const string TurnDuePartitionFormat = "TURN_DUE#{0:D2}";

    /// <summary>Format for a pending result shard, such as <c>SESSION_RESULTS#07</c>.</summary>
    internal const string PublicationPartitionFormat = "SESSION_RESULTS#{0:D2}";

    /// <summary>Format for a turn due-time index sort key: UTC ticks, match Guid, then player Guid.</summary>
    internal const string TurnIndexSortFormat = TimeIndexSortFormat + "#{2:N}";

    /// <summary>
    /// Creates the match partition key with <c>TURN_PRESENCE</c> as its sort key.
    /// </summary>
    /// <param name="matchId">The match identifier formatted with the compact Guid format.</param>
    /// <returns>A DynamoDB key with <c>PK=MATCH#{matchId:N}</c> and <c>SK=TURN_PRESENCE</c>.</returns>
    internal static Dictionary<string, AttributeValue> TurnPresenceKey(Guid matchId)
    {
        return MatchKey(matchId, TurnPresenceSortKey);
    }

    /// <summary>
    /// Creates the key for a player's turn registration within a match.
    /// </summary>
    /// <param name="matchId">The match identifier used in the partition key.</param>
    /// <param name="playerId">The player identifier used in the sort key.</param>
    /// <returns>A DynamoDB key with <c>PK=MATCH#{matchId:N}</c> and <c>SK=TURN#{playerId:N}</c>.</returns>
    internal static Dictionary<string, AttributeValue> TurnKey(Guid matchId, Guid playerId)
    {
        return MatchKey(matchId, string.Format(CultureInfo.InvariantCulture, TurnSortFormat, playerId));
    }

    /// <summary>
    /// Creates a key in the match partition with the supplied sort key.
    /// </summary>
    /// <param name="matchId">The match identifier formatted with the compact Guid format.</param>
    /// <param name="sortKey">The sort key to use for the item.</param>
    /// <returns>A DynamoDB key with <c>PK=MATCH#{matchId:N}</c> and the supplied sort key.</returns>
    internal static Dictionary<string, AttributeValue> MatchKey(Guid matchId, string sortKey)
    {
        return new()
        {
            [KeyAttributes.PK] = new(string.Format(CultureInfo.InvariantCulture, MatchPartitionFormat, matchId)),
            [KeyAttributes.SK] = new(sortKey)
        };
    }

    /// <summary>
    /// Creates the key of a cached match analysis.
    /// </summary>
    /// <param name="matchId">The analysed match.</param>
    /// <param name="version">The analysis version; it is hashed because it can be long.</param>
    /// <returns>A DynamoDB key with <c>PK=ANALYSIS#{matchId:N}</c> and <c>SK=VERSION#{sha256(version):X}</c>.</returns>
    internal static Dictionary<string, AttributeValue> AnalysisKey(Guid matchId, string version)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        return new()
        {
            [KeyAttributes.PK] = new(string.Format(CultureInfo.InvariantCulture, AnalysisPartitionFormat, matchId)),
            [KeyAttributes.SK] = new(string.Format(CultureInfo.InvariantCulture, AnalysisVersionSortFormat, hash))
        };
    }

    /// <summary>
    /// Creates the partition key used to look up a player's sessions.
    /// </summary>
    /// <param name="player">The player identifier.</param>
    /// <returns>A key in the form <c>SESSIONPLAYER#{player:N}</c>.</returns>
    internal static string SessionPlayerPartition(Guid player)
    {
        return string.Format(CultureInfo.InvariantCulture, SessionPlayerPartitionFormat, player);
    }

    /// <summary>
    /// Creates the key for a player's session entry.
    /// </summary>
    /// <param name="player">The player identifier used in the partition key.</param>
    /// <param name="match">The match identifier used in the sort key.</param>
    /// <returns>A DynamoDB key with <c>PK=SESSIONPLAYER#{player:N}</c> and <c>SK={match:N}</c>.</returns>
    internal static Dictionary<string, AttributeValue> SessionPlayerKey(Guid player, Guid match)
    {
        return new()
        {
            [KeyAttributes.PK] = new(SessionPlayerPartition(player)),
            [KeyAttributes.SK] = new(string.Format(CultureInfo.InvariantCulture, SessionPlayerSortFormat, match))
        };
    }

    /// <summary>
    /// Creates the key of the session count shard that tracks the specified match.
    /// </summary>
    /// <param name="matchId">The match whose creation or removal is counted.</param>
    /// <returns>A DynamoDB key with <c>PK=SESSIONS</c> and <c>SK=COUNT#{shard:D2}</c>.</returns>
    internal static Dictionary<string, AttributeValue> SessionCountKey(Guid matchId)
    {
        // A stable shard per match keeps its increment and decrement on the same item.
        var shard = Shard(matchId, SessionCountShards);
        var sortKey = string.Format(CultureInfo.InvariantCulture, "{0}{1:D2}", SessionCountShardPrefix, shard);
        return new() { [KeyAttributes.PK] = new(SessionCountPartition), [KeyAttributes.SK] = new(sortKey) };
    }

    /// <summary>
    /// Creates the due-work partition shard that holds the item of the specified Guid.
    /// </summary>
    /// <param name="format">A due-work partition format with one shard placeholder, such as <see cref="TurnDuePartitionFormat"/>.</param>
    /// <param name="id">The match or request Guid that selects the shard.</param>
    /// <returns>The partition of the shard, such as <c>TURN_DUE#07</c>.</returns>
    internal static string WorkPartition(string format, Guid id)
    {
        return WorkPartition(format, Shard(id, WorkShards));
    }

    /// <summary>
    /// Creates a due-work partition shard.
    /// </summary>
    /// <param name="format">A due-work partition format with one shard placeholder, such as <see cref="TurnDuePartitionFormat"/>.</param>
    /// <param name="shard">The shard number, from zero to <see cref="WorkShards"/> minus one.</param>
    /// <returns>The partition of the shard, such as <c>TURN_DUE#07</c>.</returns>
    internal static string WorkPartition(string format, int shard)
    {
        return string.Format(CultureInfo.InvariantCulture, format, shard);
    }

    /// <summary>
    /// Selects a stable shard for a Guid.
    /// </summary>
    /// <param name="id">The Guid that selects the shard.</param>
    /// <param name="shards">The number of shards.</param>
    /// <returns>A shard number from zero to <paramref name="shards"/> minus one.</returns>
    internal static int Shard(Guid id, int shards)
    {
        return (int)(BitConverter.ToUInt32(id.ToByteArray(), 0) % (uint)shards);
    }
}
