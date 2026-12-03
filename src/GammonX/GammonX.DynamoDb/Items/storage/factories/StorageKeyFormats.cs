namespace GammonX.DynamoDb.Items;

/// <summary>Persisted key formats shared by the storage item factories.</summary>
internal static class StorageKeyFormats
{
    internal const string MatchPrefix = "MATCH#";
    internal const string MatchPartition = MatchPrefix + "{0:D}";
    internal const string PlayerPartition = "PLAYER#{0:D}";
    internal const string GamePrefix = "GAME#";
    internal const string GamePartition = GamePrefix + "{0:D}";
    internal const string History = "HISTORY";
    internal const string Profile = "PROFILE";
    internal const string DetailsPrefix = "DETAILS#";
    internal const string MatchDetails = DetailsPrefix + "{0}";
    internal const string GameDetails = GamePartition + "#{1}";
    internal const string MatchIndexFilter = MatchPrefix + "{0}#{1}#{2}";
    internal const string MatchIndex = MatchIndexFilter + "#{3}";
    internal const string GameIndex = GamePrefix + "{0}#{1}";
    internal const string RatingPrefix = "RATING#";
    internal const string Rating = RatingPrefix + "{0}#{1}";
    internal const string StatsPrefix = "STATS#";
    internal const string Stats = StatsPrefix + "{0}#{1}#{2}";
    internal const string RatingPeriod = MatchIndexFilter + "#{3:D}";
    internal const string UnfinishedResult = "NOTFINISHED#{0:D}";
}
