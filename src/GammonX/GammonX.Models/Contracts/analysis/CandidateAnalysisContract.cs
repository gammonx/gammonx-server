using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents an evaluated alternative of a checker decision.
/// </summary>
[DataContract]
public sealed class CandidateAnalysisContract
{
    /// <summary>
    /// Gets or sets the checker steps of the candidate in the same orientation as the replay board.
    /// The game server uses the caller's live coordinates even when the board is omitted.
    /// </summary>
    [DataMember(Name = "moves")]
    public MoveContract[] Moves { get; set; } = [];

    /// <summary>
    /// Gets or sets the value for the moving player: match winning chance in matches, money equity in cash games.
    /// </summary>
    [DataMember(Name = "value")]
    public double Value { get; set; }

    /// <summary>
    /// Gets or sets the moving player's probability (0 to 1) of winning the game, including gammons and backgammons.
    /// </summary>
    [DataMember(Name = "gameWinProbability", EmitDefaultValue = false)]
    public double? GameWinProbability { get; set; }

    /// <summary>
    /// Gets or sets the equity lost against the best candidate (EMG in matches, money equity in cash games).
    /// </summary>
    [DataMember(Name = "loss")]
    public double Loss { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the player played this candidate.
    /// </summary>
    [DataMember(Name = "played")]
    public bool Played { get; set; }
}
