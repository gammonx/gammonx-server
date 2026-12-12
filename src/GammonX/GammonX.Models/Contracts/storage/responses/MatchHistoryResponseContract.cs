using GammonX.Models.Enums;

using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the stored history of a match.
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
}
