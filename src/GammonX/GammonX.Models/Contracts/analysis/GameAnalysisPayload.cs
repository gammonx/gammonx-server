using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the analysis of one game.
/// </summary>
[DataContract]
public sealed class GameAnalysisPayload : ResponsePayload
{
    /// <summary>
    /// Gets or sets the id of the game.
    /// </summary>
    [DataMember(Name = "gameId")]
    public Guid GameId { get; set; }

    /// <summary>
    /// Gets or sets the game modus.
    /// </summary>
    [DataMember(Name = "modus")]
    public GameModus Modus { get; set; }

    /// <summary>
    /// Gets or sets the analysis version (net, reference depth and thresholds).
    /// </summary>
    [DataMember(Name = "version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the summary of the white player.
    /// </summary>
    [DataMember(Name = "white")]
    public PlayerAnalysisSummaryContract White { get; set; } = new();

    /// <summary>
    /// Gets or sets the summary of the black player.
    /// </summary>
    [DataMember(Name = "black")]
    public PlayerAnalysisSummaryContract Black { get; set; } = new();

    /// <summary>
    /// Gets or sets the analysed decisions of both players in chronological order.
    /// </summary>
    [DataMember(Name = "decisions")]
    public DecisionAnalysisContract[] Decisions { get; set; } = [];
}
