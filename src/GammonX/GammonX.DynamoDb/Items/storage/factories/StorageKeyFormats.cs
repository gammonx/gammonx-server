namespace GammonX.DynamoDb.Items;

/// <summary>
/// Defines persisted partition and sort key formats shared by the storage item factories.
/// </summary>
/// <remarks>
/// <para>Guid placeholders using <c>D</c> are canonical hyphenated Guids. Unformatted placeholders contain
/// the corresponding enum name, outcome, or identifier.</para>
/// <para>Examples:</para>
/// <code>
/// Match:                 PK=MATCH#{matchId:D}, SK=DETAILS#{WON|LOST}
/// Unfinished match:      PK=MATCH#{matchId:D}, SK=DETAILS#NOTFINISHED#{playerId:D}
/// Game:                  PK=MATCH#{matchId:D}, SK=GAME#{gameId:D}#{WON|LOST}
/// Player profile:        PK=PLAYER#{playerId:D}, SK=PROFILE
/// Player rating:         PK=PLAYER#{playerId:D}, SK=RATING#{variant}#{type}
/// Player stats:          PK=PLAYER#{playerId:D}, SK=STATS#{variant}#{type}#{modus}
/// Rating period:         PK=PLAYER#{playerId:D}, SK=MATCH#{variant}#{type}#{modus}#{matchId:D}
/// Match index:           GSI1SK=MATCH#{variant}#{type}#{modus}#{WON|LOST}
/// Unfinished match index:GSI1SK=MATCH#{variant}#{type}#{modus}#NOTFINISHED#{playerId:D}
/// Game index:            GSI1SK=GAME#{modus}#{WON|LOST}
/// </code>
/// </remarks>
internal static class StorageKeyFormats
{
    /// <summary>Prefix for match partition keys and match index sort keys.</summary>
    internal const string MatchPrefix = "MATCH#";

    /// <summary>Format for a match partition key, such as <c>MATCH#{matchId:D}</c>.</summary>
    internal const string MatchPartition = MatchPrefix + "{0:D}";

    /// <summary>Format for a player's partition key, such as <c>PLAYER#{playerId:D}</c>.</summary>
    internal const string PlayerPartition = "PLAYER#{0:D}";

    /// <summary>Prefix for game partition keys and game index sort keys.</summary>
    internal const string GamePrefix = "GAME#";

    /// <summary>Format for a game partition key, such as <c>GAME#{gameId:D}</c>.</summary>
    internal const string GamePartition = GamePrefix + "{0:D}";

    /// <summary>Sort key identifying match history items.</summary>
    internal const string History = "HISTORY";

    /// <summary>Sort key identifying a player's profile item.</summary>
    internal const string Profile = "PROFILE";

    /// <summary>Prefix for the detailed result sort keys of match items.</summary>
    internal const string DetailsPrefix = "DETAILS#";

    /// <summary>Format for a match result sort key; the argument is its outcome or unfinished-result marker.</summary>
    internal const string MatchDetails = DetailsPrefix + "{0}";

    /// <summary>Format for a game result sort key, containing the game Guid and its outcome or unfinished-result marker.</summary>
    internal const string GameDetails = GamePartition + "#{1}";

    /// <summary>Format for the match index filter prefix, containing variant, match type, and mode in that order.</summary>
    internal const string MatchIndexFilter = MatchPrefix + "{0}#{1}#{2}";

    /// <summary>Format for a match index sort key, appending the outcome or unfinished-result marker to <see cref="MatchIndexFilter"/>.</summary>
    internal const string MatchIndex = MatchIndexFilter + "#{3}";

    /// <summary>Format for a game index sort key, containing game mode and outcome.</summary>
    internal const string GameIndex = GamePrefix + "{0}#{1}";

    /// <summary>Prefix for player rating sort keys.</summary>
    internal const string RatingPrefix = "RATING#";

    /// <summary>Format for a player's rating sort key, containing variant and match type.</summary>
    internal const string Rating = RatingPrefix + "{0}#{1}";

    /// <summary>Prefix for player statistics sort keys.</summary>
    internal const string StatsPrefix = "STATS#";

    /// <summary>Format for a player's statistics sort key, containing variant, match type, and mode.</summary>
    internal const string Stats = StatsPrefix + "{0}#{1}#{2}";

    /// <summary>Format for a rating-period sort key, containing variant, match type, mode, and a hyphenated match Guid.</summary>
    internal const string RatingPeriod = MatchIndexFilter + "#{3:D}";

    /// <summary>Format for an unfinished result marker, appending the player's hyphenated Guid for uniqueness.</summary>
    internal const string UnfinishedResult = "NOTFINISHED#{0:D}";
}
