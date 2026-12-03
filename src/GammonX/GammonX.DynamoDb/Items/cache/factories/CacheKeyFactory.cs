using System.Globalization;
using Amazon.DynamoDBv2.Model;

namespace GammonX.DynamoDb.Items;

/// <summary>Persisted key formats shared by cache item factories and repository operations.</summary>
internal static class CacheKeyFactory
{
    private const string SessionPlayerPartitionFormat = "SESSIONPLAYER#{0:N}";
    private const string SessionPlayerSortFormat = "{0:N}";
    private const string SessionCountPartition = "SESSIONS";
    private const string SessionCountSortKey = "COUNT";

    internal const string MatchPartitionFormat = "MATCH#{0:N}";
    internal const string SessionSortKey = "SESSION";
    internal const string RevisionPrefix = "REV#";
    internal const string RevisionSortFormat = RevisionPrefix + "{0:D19}";
    internal const string PagePrefix = "PAGE#";
    internal const string PageSortFormat = PagePrefix + "{0}";

    internal const string TicketPartitionFormat = "TICKET#{0:N}";
    internal const string TicketSortKey = "TICKET";
    internal const string QueueIndexPartitionFormat = "QUEUE#{0}#{1}#{2}";
    internal const string TimeIndexSortFormat = "{0:D19}#{1:N}";
    internal const string TimeIndexUpperBoundFormat = "{0:D19}#~";
    internal const string LobbySortKey = "LOBBY";
    internal const string LobbyExpiryPartition = "LOBBY_EXPIRY";

    internal const string PlayerPartitionFormat = "PLAYER#{0:N}";
    internal const string ParticipationSortKey = "PARTICIPATION";

    internal const string ReceiptPartitionFormat = "REQUEST#{0:N}";
    internal const string ReceiptSortKey = "RECEIPT";

    internal const string TurnPrefix = "TURN#";
    internal const string TurnSortFormat = TurnPrefix + "{0:N}";
    internal const string TurnDuePartition = "TURN_DUE";
    internal const string TurnIndexSortFormat = TimeIndexSortFormat + "#{2:N}";

    internal static string SessionPlayerPartition(Guid player)
    {
        return string.Format(CultureInfo.InvariantCulture, SessionPlayerPartitionFormat, player);
    }

    internal static Dictionary<string, AttributeValue> SessionPlayerKey(Guid player, Guid match)
    {
        return new()
        {
            [KeyAttributes.PK] = new(SessionPlayerPartition(player)),
            [KeyAttributes.SK] = new(string.Format(CultureInfo.InvariantCulture, SessionPlayerSortFormat, match))
        };
    }

    internal static Dictionary<string, AttributeValue> SessionCountKey()
    {
        return new() { [KeyAttributes.PK] = new(SessionCountPartition), [KeyAttributes.SK] = new(SessionCountSortKey) };
    }
}
