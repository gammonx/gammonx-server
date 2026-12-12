using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Requests the analysis of every game of a match.
/// </summary>
/// <remarks>
/// The history uses the binary encoding of the stored match history items (GZip-compressed UTF-8 MAT text of the
/// whole match) as a base64 string. The score before each game is derived from the preceding games.
/// </remarks>
[DataContract]
public sealed class AnalyzeMatchRequestContract
{
    /// <summary>
    /// Gets or sets the match history: the base64 string of the GZip-compressed history text of all games.
    /// </summary>
    [DataMember(Name = "history", IsRequired = true)]
    public string History { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the format of the history text.
    /// </summary>
    [DataMember(Name = "format", IsRequired = true)]
    public HistoryFormat Format { get; set; } = HistoryFormat.MAT;

    /// <summary>
    /// Gets or sets the points needed to win the match, or <c>null</c> for a cash game (money play).
    /// </summary>
    [DataMember(Name = "matchLength", IsRequired = false)]
    public int? MatchLength { get; set; }
}
