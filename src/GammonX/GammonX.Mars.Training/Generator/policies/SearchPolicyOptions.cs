namespace GammonX.Mars.Training.Generator;

/// <summary>Controls selective two-ply search and the policies compared on full audits.</summary>
/// <param name="PilotGapMax">Largest one-ply equity gap to search outside audits.</param>
/// <param name="PilotTopK">Maximum candidates on a selective search.</param>
/// <param name="AuditProbability">Probability of searching every legal move.</param>
/// <param name="PolicyGaps">Gap limits to compare on audited decisions.</param>
/// <param name="PolicyTopK">Candidate limits to compare for each gap.</param>
/// <param name="MinRegretRecall">Minimum fraction of full-search regret a policy must retain.</param>
/// <param name="TieTolerance">Equity difference treated as a tie.</param>
/// <param name="HardMin">Minimum regret of a material move change.</param>
/// <param name="AgreementDeltaMin">Minimum absolute value shift when the selected move stays the same.</param>
internal sealed record SearchPolicyOptions(double PilotGapMax, int PilotTopK, double AuditProbability, double[] PolicyGaps,
    int[] PolicyTopK, double MinRegretRecall, double TieTolerance, double HardMin, double AgreementDeltaMin);
