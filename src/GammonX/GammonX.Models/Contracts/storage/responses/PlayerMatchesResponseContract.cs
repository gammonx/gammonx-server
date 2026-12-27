using GammonX.Models.Enums;

using System.Runtime.Serialization;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents one page of a player's matches, newest first.
/// </summary>
[DataContract]
public sealed class PlayerMatchesResponseContract : BaseResponseContract
{
    /// <summary>
    /// Gets or sets the matches of the page, ordered by their end time, newest first.
    /// </summary>
    [DataMember(Name = "Matches")]
    public List<MatchSummaryContract> Matches { get; set; } = [];

    /// <summary>
    /// Gets or sets the opaque cursor of the next page, or <c>null</c> on the last page.
    /// </summary>
    [DataMember(Name = "NextCursor")]
    public string? NextCursor { get; set; }
}

/// <summary>
/// Summarizes one match of a player.
/// </summary>
[DataContract]
public sealed class MatchSummaryContract
{
    /// <summary>
    /// Gets or sets the id of the match.
    /// </summary>
    [DataMember(Name = "Id")]
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the variant.
    /// </summary>
    [DataMember(Name = "Variant")]
    public MatchVariant Variant { get; set; }

    /// <summary>
    /// Gets or sets the match type.
    /// </summary>
    [DataMember(Name = "Type")]
    public MatchType Type { get; set; }

    /// <summary>
    /// Gets or sets the match modus.
    /// </summary>
    [DataMember(Name = "Modus")]
    public MatchModus Modus { get; set; }

    /// <summary>
    /// Gets or sets the bot level of a bot match.
    /// </summary>
    [DataMember(Name = "BotLevel")]
    public BotLevel BotLevel { get; set; }

    /// <summary>
    /// Gets or sets the result of the player.
    /// </summary>
    [DataMember(Name = "Result")]
    public MatchResult Result { get; set; }

    /// <summary>
    /// Gets or sets the points of the player.
    /// </summary>
    [DataMember(Name = "Points")]
    public int Points { get; set; }

    /// <summary>
    /// Gets or sets the opponent's recorded points, or <c>null</c> if the match item has no opponent score.
    /// </summary>
    [DataMember(Name = "OpponentPoints")]
    public int? OpponentPoints { get; set; }

    /// <summary>
    /// Gets or sets the number of games played.
    /// </summary>
    [DataMember(Name = "Length")]
    public int Length { get; set; }

    /// <summary>
    /// Gets or sets the UTC start time.
    /// </summary>
    [DataMember(Name = "StartedAt")]
    public DateTime StartedAt { get; set; }

    /// <summary>
    /// Gets or sets the UTC end time.
    /// </summary>
    [DataMember(Name = "EndedAt")]
    public DateTime EndedAt { get; set; }
}
