using GammonX.Models.Enums;

using System.Runtime.Serialization;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the stored history of a match and the match context its analysis needs.
/// </summary>
/// <remarks>
/// <see cref="Data"/> keeps the binary encoding of the stored item (GZip-compressed MAT text) as a base64 string,
/// so it can be passed to the analysis endpoint without decoding.
/// </remarks>
[DataContract]
public sealed class MatchHistoryResponseContract : BaseResponseContract
{
    /// <summary>
    /// Gets or sets the id of the match.
    /// </summary>
    [DataMember(Name = "MatchId")]
    public Guid MatchId { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a history is stored for the match.
    /// </summary>
    [DataMember(Name = "Found")]
    public bool Found { get; set; }

    /// <summary>
    /// Gets or sets the format of the history text.
    /// </summary>
    [DataMember(Name = "Format")]
    public HistoryFormat Format { get; set; }

    /// <summary>
    /// Gets or sets the base64 string of the GZip-compressed history text, or <c>null</c> if none is stored.
    /// </summary>
    [DataMember(Name = "Data")]
    public string? Data { get; set; }

    /// <summary>
    /// Gets or sets the variant of the match.
    /// </summary>
    [DataMember(Name = "Variant")]
    public MatchVariant Variant { get; set; }

    /// <summary>
    /// Gets or sets the modus of the match.
    /// </summary>
    [DataMember(Name = "Modus")]
    public MatchModus Modus { get; set; }

    /// <summary>
    /// Gets or sets the type of the match; it gives the match length of the analysis.
    /// </summary>
    [DataMember(Name = "Type")]
    public MatchType Type { get; set; }

    /// <summary>
    /// Gets or sets the players of the match, read from its stored match items; empty if none is stored.
    /// </summary>
    [DataMember(Name = "Players")]
    public List<MatchParticipantContract> Players { get; set; } = [];
}

/// <summary>
/// Represents one player of a stored match.
/// </summary>
[DataContract]
public sealed class MatchParticipantContract
{
    /// <summary>
    /// Gets or sets the id of the player.
    /// </summary>
    [DataMember(Name = "PlayerId")]
    public Guid PlayerId { get; set; }

    /// <summary>
    /// Gets or sets the rating change the match caused, or <c>null</c> if the match is not ranked or its rating
    /// is not calculated yet.
    /// </summary>
    [DataMember(Name = "RatingChange")]
    public double? RatingChange { get; set; }
}
