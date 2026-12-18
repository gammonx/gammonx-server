using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Requests the analysis of one game.
/// </summary>
/// <remarks>
/// The history uses the binary encoding of the stored history items (GZip-compressed UTF-8 MAT text) as a base64
/// string, so a stored history is passed on without decoding and the request stays small.
/// </remarks>
[DataContract]
public sealed class AnalyzeGameRequestContract
{
    /// <summary>
    /// Gets or sets the game history: the base64 string of the GZip-compressed history text.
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

    /// <summary>
    /// Gets or sets the match points of the white player before the game.
    /// </summary>
    [DataMember(Name = "whitePoints", IsRequired = false)]
    public int WhitePoints { get; set; }

    /// <summary>
    /// Gets or sets the match points of the black player before the game.
    /// </summary>
    [DataMember(Name = "blackPoints", IsRequired = false)]
    public int BlackPoints { get; set; }
}
