using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the analysis of every game of a match.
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
    /// Gets or sets the summary of the white player over all games.
    /// </summary>
    [DataMember(Name = "white")]
    public PlayerAnalysisSummaryContract White { get; set; } = new();

    /// <summary>
    /// Gets or sets the summary of the black player over all games.
    /// </summary>
    [DataMember(Name = "black")]
    public PlayerAnalysisSummaryContract Black { get; set; } = new();

    /// <summary>
    /// Gets or sets the analyses of the games in the order they were played.
    /// </summary>
    [DataMember(Name = "games")]
    public GameAnalysisPayload[] Games { get; set; } = [];
}
