using GammonX.Models.Enums;

using System.Runtime.Serialization;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the match analysis as one of its players sees it: both players as aggregates, without decisions.
/// </summary>
[DataContract]
public sealed class MatchAnalysisViewPayload : ResponsePayload
{
    /// <summary>
    /// Gets or sets the id of the match.
    /// </summary>
    [DataMember(Name = "matchId")]
    public Guid MatchId { get; set; }

    /// <summary>
    /// Gets or sets the variant of the match.
    /// </summary>
    [DataMember(Name = "variant")]
    public MatchVariant Variant { get; set; }

    /// <summary>
    /// Gets or sets the modus of the match.
    /// </summary>
    [DataMember(Name = "modus")]
    public MatchModus Modus { get; set; }

    /// <summary>
    /// Gets or sets the type of the match.
    /// </summary>
    [DataMember(Name = "type")]
    public MatchType Type { get; set; }

    /// <summary>
    /// Gets or sets the analysis version the match was graded with.
    /// </summary>
    [DataMember(Name = "version")]
    public string Version { get; set; } = string.Empty;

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
    /// Gets or sets the rating change of the white player, or <c>null</c> if the match is not ranked or its rating is
    /// not calculated yet.
    /// </summary>
    [DataMember(Name = "whiteRatingChange")]
    public double? WhiteRatingChange { get; set; }

    /// <summary>
    /// Gets or sets the rating change of the black player, or <c>null</c> if the match is not ranked or its rating is
    /// not calculated yet.
    /// </summary>
    [DataMember(Name = "blackRatingChange")]
    public double? BlackRatingChange { get; set; }

    /// <summary>
    /// Gets or sets the game analyses in the order they were played, without their decisions.
    /// </summary>
    [DataMember(Name = "games")]
    public GameAnalysisPayload[] Games { get; set; } = [];
}
