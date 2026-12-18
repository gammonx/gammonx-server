using System.Runtime.Serialization;

namespace GammonX.Models.Contracts;

/// <summary>
/// Summarizes the analysed decisions and the luck of one player in a game or a match.
/// </summary>
/// <remarks>
/// Equity losses are in EMG for 5- and 7-point matches and in cubeless money equity for cash games. Luck is in
/// match winning chances (cash games: money equity / 2). See <c>docs/match-analysis.md</c> for the definitions.
/// </remarks>
[DataContract]
public sealed class PlayerAnalysisSummaryContract
{
    /// <summary>
    /// Gets or sets the id of the player.
    /// </summary>
    [DataMember(Name = "playerId")]
    public Guid PlayerId { get; set; }

    /// <summary>
    /// Gets or sets the points awarded to this player in the game or match.
    /// </summary>
    [DataMember(Name = "points", EmitDefaultValue = false)]
    public int? Points { get; set; }

    /// <summary>
    /// Gets or sets the counted checker decisions per class.
    /// </summary>
    [DataMember(Name = "checker")]
    public DecisionClassCountsContract Checker { get; set; } = new();

    /// <summary>
    /// Gets or sets the counted cube decisions per class.
    /// </summary>
    [DataMember(Name = "cube")]
    public DecisionClassCountsContract Cube { get; set; } = new();

    /// <summary>
    /// Gets or sets the summed equity loss of the counted checker decisions.
    /// </summary>
    [DataMember(Name = "checkerEquityLoss")]
    public double CheckerEquityLoss { get; set; }

    /// <summary>
    /// Gets or sets the summed equity loss of the counted cube decisions.
    /// </summary>
    [DataMember(Name = "cubeEquityLoss")]
    public double CubeEquityLoss { get; set; }

    /// <summary>
    /// Gets or sets the summed loss in match winning chances, or <c>null</c> for cash games.
    /// </summary>
    [DataMember(Name = "mwcLoss")]
    public double? MwcLoss { get; set; }

    /// <summary>
    /// Gets or sets the summed luck of the player's rolls.
    /// </summary>
    [DataMember(Name = "luck")]
    public double Luck { get; set; }

    /// <summary>
    /// Gets or sets the summed luck of the opponent's rolls.
    /// </summary>
    [DataMember(Name = "opponentLuck")]
    public double OpponentLuck { get; set; }

    /// <summary>
    /// Gets the summed equity loss of all counted decisions.
    /// </summary>
    [DataMember(Name = "equityLoss")]
    public double EquityLoss => CheckerEquityLoss + CubeEquityLoss;

    /// <summary>
    /// Gets the error rate of all counted decisions: 1000 × equity loss / decisions.
    /// </summary>
    [DataMember(Name = "errorRate")]
    public double ErrorRate => CalculateErrorRate(EquityLoss, Checker.Total + Cube.Total);

    /// <summary>
    /// Gets the error rate of the counted checker decisions.
    /// </summary>
    [DataMember(Name = "checkerErrorRate")]
    public double CheckerErrorRate => CalculateErrorRate(CheckerEquityLoss, Checker.Total);

    /// <summary>
    /// Gets the error rate of the counted cube decisions.
    /// </summary>
    [DataMember(Name = "cubeErrorRate")]
    public double CubeErrorRate => CalculateErrorRate(CubeEquityLoss, Cube.Total);

    /// <summary>
    /// Gets the luck factor in percent: <c>clamp(50 + 100 × (luck − opponent luck), 0, 100)</c>.
    /// </summary>
    /// <remarks>
    /// 50 % means neutral dice; 100 % means the dice alone carried the player from 50 % to a win.
    /// </remarks>
    [DataMember(Name = "luckFactor")]
    public double LuckFactor => Math.Clamp(50d + 100d * (Luck - OpponentLuck), 0d, 100d);

    /// <summary>
    /// Adds the summaries of one player over several games.
    /// </summary>
    /// <param name="summaries">The summaries of the same player.</param>
    /// <returns>The combined summary.</returns>
    /// <exception cref="ArgumentException">The summaries belong to different players or are empty.</exception>
    public static PlayerAnalysisSummaryContract Combine(IReadOnlyCollection<PlayerAnalysisSummaryContract> summaries)
    {
        ArgumentNullException.ThrowIfNull(summaries);

        if (summaries.Count == 0)
        {
            throw new ArgumentException("At least one summary is required.", nameof(summaries));
        }

        var playerId = summaries.First().PlayerId;
        var samePlayer = summaries.All(summary => summary.PlayerId == playerId);
        if (!samePlayer)
        {
            throw new ArgumentException("All summaries must belong to the same player.", nameof(summaries));
        }

        var hasMwc = summaries.All(summary => summary.MwcLoss.HasValue);
        return new PlayerAnalysisSummaryContract
        {
            PlayerId = playerId,
            Points = summaries.All(summary => summary.Points.HasValue)
                ? summaries.Sum(summary => summary.Points!.Value) : null,
            Checker = DecisionClassCountsContract.Combine(summaries.Select(summary => summary.Checker)),
            Cube = DecisionClassCountsContract.Combine(summaries.Select(summary => summary.Cube)),
            CheckerEquityLoss = summaries.Sum(summary => summary.CheckerEquityLoss),
            CubeEquityLoss = summaries.Sum(summary => summary.CubeEquityLoss),
            MwcLoss = hasMwc ? summaries.Sum(summary => summary.MwcLoss!.Value) : null,
            Luck = summaries.Sum(summary => summary.Luck),
            OpponentLuck = summaries.Sum(summary => summary.OpponentLuck),
        };
    }

    private static double CalculateErrorRate(double equityLoss, int decisions)
    {
        return decisions == 0 ? 0d : 1000d * equityLoss / decisions;
    }
}
