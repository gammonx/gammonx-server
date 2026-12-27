using GammonX.Models.Enums;

using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Represents the grade of one decision of a game.
/// </summary>
/// <remarks>
/// Only counted checker errors and blunders include a position for replay.
/// Fields of the other decision kind are left out.
/// </remarks>
[DataContract]
public sealed class DecisionAnalysisContract
{
    /// <summary>
    /// Gets or sets the kind of the decision.
    /// </summary>
    [DataMember(Name = "kind")]
    public DecisionKind Kind { get; set; }

    /// <summary>
    /// Gets or sets the zero-based turn (dice roll) of the game the decision belongs to; cube decisions belong to
    /// the roll that follows them.
    /// </summary>
    [DataMember(Name = "turnIndex")]
    public int TurnIndex { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the deciding player occupied the recorded white seat.
    /// </summary>
    [DataMember(Name = "isWhite")]
    public bool IsWhite { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the decision counts in the summaries (forced rolls and clear
    /// "no double" positions do not).
    /// </summary>
    [DataMember(Name = "counted")]
    public bool Counted { get; set; }

    /// <summary>
    /// Gets or sets the grade, or <c>null</c> if the decision is not counted.
    /// </summary>
    [DataMember(Name = "class", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DecisionClass? Class { get; set; }

    /// <summary>
    /// Gets or sets the equity lost against the best alternative (EMG in matches, money equity in cash games).
    /// </summary>
    [DataMember(Name = "loss")]
    public double Loss { get; set; }

    /// <summary>
    /// Gets or sets the match winning chance lost against the best alternative, or <c>null</c> in cash games.
    /// </summary>
    [DataMember(Name = "mwcLoss", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MwcLoss { get; set; }

    /// <summary>
    /// Gets or sets the board before the first move of a checker error or blunder.
    /// Mars returns the recorded position. The game server shows the caller as white.
    /// The played candidate uses the recorded move order on this board.
    /// </summary>
    [DataMember(Name = "boardBefore", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoardModelContract? BoardBefore { get; set; }

    /// <summary>
    /// Gets or sets the rolled dice of a checker decision; doubles hold four values.
    /// </summary>
    [DataMember(Name = "dice", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Dice { get; set; }

    /// <summary>
    /// Gets or sets the luck of the roll of a checker decision, in match winning chances (cash games: money
    /// equity / 2).
    /// </summary>
    [DataMember(Name = "luck", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Luck { get; set; }

    /// <summary>
    /// Gets or sets the best candidates of a checker decision in ranking order, plus the played candidate.
    /// </summary>
    [DataMember(Name = "candidates", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CandidateAnalysisContract[]? Candidates { get; set; }

    /// <summary>
    /// Gets or sets the action of a cube decision.
    /// </summary>
    [DataMember(Name = "action", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CubeAction? Action { get; set; }

    /// <summary>
    /// Gets or sets the best action of a cube decision.
    /// </summary>
    [DataMember(Name = "bestAction", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CubeAction? BestAction { get; set; }

    /// <summary>
    /// Gets or sets the match winning chances of a cube decision.
    /// </summary>
    [DataMember(Name = "cube", EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CubeEquitiesContract? Cube { get; set; }
}
