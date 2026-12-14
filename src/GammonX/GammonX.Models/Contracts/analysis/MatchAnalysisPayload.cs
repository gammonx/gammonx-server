using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents match analysis for a set of games.
/// </summary>
[DataContract]
public sealed class MatchAnalysisPayload : ResponsePayload
{
    /// <summary>
    /// Gets or sets the id of the match.
    /// </summary>
    [DataMember(Name = "matchId")]
    public Guid MatchId { get; set; }

    /// <summary>
    /// Gets or sets the summary of the white player over the returned games.
    /// </summary>
    [DataMember(Name = "white")]
    public PlayerAnalysisSummaryContract White { get; set; } = new();

    /// <summary>
    /// Gets or sets the summary of the black player over the returned games.
    /// </summary>
    [DataMember(Name = "black")]
    public PlayerAnalysisSummaryContract Black { get; set; } = new();

    /// <summary>
    /// Gets or sets the selected game analyses in the order they were played.
    /// </summary>
    [DataMember(Name = "games")]
    public GameAnalysisPayload[] Games { get; set; } = [];

    /// <summary>
    /// Creates a match analysis by combining the player summaries of its games.
    /// </summary>
    /// <param name="matchId">The owning match.</param>
    /// <param name="games">One or more analysed games of the match, in the order they were played.</param>
    /// <returns>The game analyses and the combined summaries for both players.</returns>
    /// <exception cref="ArgumentException">There are no games or the player IDs differ between games.</exception>
    public static MatchAnalysisPayload FromGames(Guid matchId, GameAnalysisPayload[] games)
    {
        ArgumentNullException.ThrowIfNull(games);

        return new MatchAnalysisPayload
        {
            MatchId = matchId,
            White = PlayerAnalysisSummaryContract.Combine(games.Select(game => game.White).ToArray()),
            Black = PlayerAnalysisSummaryContract.Combine(games.Select(game => game.Black).ToArray()),
            Games = games,
        };
    }
}
