namespace GammonX.Mars.Training.Sidecars;

/// <summary>A searched afterstate from the mover's perspective.</summary>
/// <param name="Id">Position ID relative to the next roller.</param>
/// <param name="Moves">Ordered checker moves as from/to pairs.</param>
/// <param name="Terminal">Whether the game ended after this move.</param>
/// <param name="Features">Mover feature vector.</param>
/// <param name="HardRank">One-based rank before search.</param>
/// <param name="Hard">Raw cubeless equity.</param>
/// <param name="Raw">Raw cumulative outcome probabilities.</param>
/// <param name="ExpertRank">One-based rank among searched moves.</param>
/// <param name="Expert">Reply-averaged equity.</param>
/// <param name="Target">Reply-averaged cumulative probabilities.</param>
internal sealed record SearchCandidate(string Id, int[][] Moves, bool Terminal, float[] Features,
    int HardRank, double Hard, float[] Raw, int ExpertRank, double Expert, float[] Target);

/// <summary>Records one roll and its searched alternatives in original rank order.</summary>
/// <param name="Game">Stable game ordinal.</param>
/// <param name="Turn">Absolute turn including the current roll.</param>
/// <param name="Before">Pre-move ID relative to the mover.</param>
/// <param name="White">Whether White moves.</param>
/// <param name="Roll">Dice including expanded doubles.</param>
/// <param name="Phase">Contact, race or bear-off.</param>
/// <param name="Legal">Number of unique legal end boards.</param>
/// <param name="Duplicates">Other orderings yielding those boards.</param>
/// <param name="Gap">Difference between the top two raw equities.</param>
/// <param name="Reason">Reason for searching or skipping.</param>
/// <param name="SearchMs">Elapsed Expert evaluation in milliseconds.</param>
/// <param name="Candidates">Searched alternatives, empty on skipped turns.</param>
/// <param name="Winner">Zero-based chosen index when searched.</param>
internal sealed record SearchDecision(int Game, int Turn, string Before, bool White, int[] Roll, string Phase,
    int Legal, int Duplicates, double Gap, string Reason, double SearchMs, SearchCandidate[] Candidates, int Winner)
{
    /// <summary>Gets the equity lost by playing the original winner, or zero if unsearched.</summary>
    internal double Regret => Candidates.Length == 0 ? 0 : Candidates[Winner].Expert - Candidates[0].Expert;
}
