using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;

namespace GammonX.Mars.Training.Validation;

/// <summary>Summarizes search outcomes for one phase or sample.</summary>
internal sealed class PhaseCounts
{
    /// <summary>Gets or sets the turns with multiple legal afterstates.</summary>
    public long Eligible { get; set; }
    /// <summary>Gets or sets the turns scored by Expert.</summary>
    public long Searched { get; set; }
    /// <summary>Gets or sets the turns where Expert preferred a different move.</summary>
    public long Changed { get; set; }
    /// <summary>Gets or sets the changes meeting the regret threshold.</summary>
    public long Material { get; set; }
    /// <summary>Gets or sets the agreements with a material equity shift.</summary>
    public long AgreementShift { get; set; }
    /// <summary>Gets or sets the regret counts in increasing intervals.</summary>
    public long[] Bins { get; set; } = new long[5];
    /// <summary>Gets or sets the summed Expert regret.</summary>
    public double TotalRegret { get; set; }
    /// <summary>Gets audited Expert winners grouped by original one-based Hard rank.</summary>
    public Dictionary<int, int> AuditRanks { get; } = new();
    /// <summary>Gets or sets the number of material errors beyond the selective gap in full audits.</summary>
    public long ConfidentMaterialMistakes { get; set; }
    /// <summary>Gets the fraction of searched turns where the winner changed.</summary>
    public double ChangeRate => Searched == 0 ? 0 : (double)Changed / Searched;

    /// <summary>Counts an eligible turn.</summary>
    /// <param name="row">Captured decision.</param>
    /// <param name="search">Thresholds for material changes.</param>
    internal void Add(SearchDecision row, SearchPolicyOptions search)
    {
        Eligible++;
        if (row.Candidates.Length == 0)
        {
            return;
        }

        Searched++;
        var regret = row.Regret;
        if (row.Reason == "audit")
        {
            int rank = row.Winner + 1;
            AuditRanks[rank] = AuditRanks.GetValueOrDefault(rank) + 1;
            if (row.Gap > search.PilotGapMax && regret >= search.HardMin)
            {
                ConfidentMaterialMistakes++;
            }
        }

        TotalRegret += regret;
        Bins[regret switch { < .005 => 0, < .015 => 1, < .030 => 2, < .080 => 3, _ => 4 }]++;
        if (row.Winner != 0)
        {
            Changed++;
            if (regret >= search.HardMin)
            {
                Material++;
            }
        }
        else if (Math.Abs(row.Candidates[0].Hard - row.Candidates[0].Expert) >= search.AgreementDeltaMin)
        {
            AgreementShift++;
        }
    }
}

/// <summary>Measures one restricted search policy against full audits.</summary>
/// <param name="gap">Maximum Hard equity gap.</param>
/// <param name="k">Candidate limit.</param>
internal sealed class PolicyScore(double gap, int k)
{
    /// <summary>Gets the maximum Hard equity gap.</summary>
    public double Gap { get; } = gap;
    /// <summary>Gets the candidate limit.</summary>
    public int K { get; } = k;
    /// <summary>Gets or sets the candidate boards searched on audits.</summary>
    public long Boards { get; set; }
    /// <summary>Gets or sets the audited material errors missed.</summary>
    public long MissedMaterial { get; set; }
    /// <summary>Gets or sets the summed regret recovered.</summary>
    public double Recovered { get; set; }
    /// <summary>Gets or sets the fraction of audit regret recovered.</summary>
    public double Recall { get; set; }
}

/// <summary>Aggregates eligible decisions and selects a policy using full audits.</summary>
internal sealed class SearchPilotStats
{
    private readonly SearchPolicyOptions _search;
    private readonly PolicyScore[] _policies;
    private readonly Dictionary<string, PhaseCounts> _phases = new()
    {
        ["contact"] = new(), ["race"] = new(), ["bearoff"] = new()
    };
    private readonly PhaseCounts _all = new();
    private readonly PhaseCounts _audit = new();
    private long _forced, _passes, _duplicates, _boards, _auditBoards;
    private double _auditMs, _topMs;

    /// <summary>Gets the count of eligible turns included so far.</summary>
    internal long Eligible => _all.Eligible;

    /// <summary>Initializes counters for the configured policy grid.</summary>
    /// <param name="search">Policy grid and acceptance thresholds.</param>
    internal SearchPilotStats(SearchPolicyOptions search)
    {
        _search = search;
        _policies = (from gap in search.PolicyGaps from k in search.PolicyTopK select new PolicyScore(gap, k)).ToArray();
    }

    /// <summary>Counts one turn and evaluates policies only for unbiased full audits.</summary>
    /// <param name="d">Captured turn.</param>
    internal void Add(SearchDecision d)
    {
        _duplicates += d.Duplicates;
        if (d.Legal == 0)
        {
            _passes++;
            return;
        }

        if (d.Legal == 1)
        {
            _forced++;
            return;
        }

        _all.Add(d, _search);
        _phases[d.Phase].Add(d, _search);
        _boards += d.Candidates.Length;
        if (d.Reason != "audit")
        {
            _topMs += d.SearchMs;
            return;
        }

        _audit.Add(d, _search);
        _auditBoards += d.Legal;
        _auditMs += d.SearchMs;

        // Counterfactual policies use only unbiased full audits and no audit override.
        foreach (var policy in _policies)
        {
            double recovered = 0;
            if (d.Gap <= policy.Gap)
            {
                int count = Math.Min(policy.K, d.Legal);
                policy.Boards += count;
                int index = SearchDecisionObserver.Best(d.Candidates.AsSpan(0, count), _search.TieTolerance);
                recovered = d.Candidates[index].Expert - d.Candidates[0].Expert;
            }

            policy.Recovered += recovered;
            if (d.Regret >= _search.HardMin && recovered < _search.HardMin)
            {
                policy.MissedMaterial++;
            }
        }
    }

    /// <summary>Minimizes board count subject to the required regret recall.</summary>
    /// <returns>The selected policy, or null when full search is required.</returns>
    internal PolicyScore? Select()
    {
        if (_audit.TotalRegret <= 0)
        {
            throw new InvalidDataException("No audit regret. Cannot select a search policy.");
        }

        foreach (var policy in _policies)
        {
            policy.Recall = policy.Recovered / _audit.TotalRegret;
        }

        return _policies.Where(p => p.Recall >= _search.MinRegretRecall)
            .OrderBy(p => p.Boards).ThenByDescending(p => p.Recall).ThenBy(p => p.K).ThenBy(p => p.Gap)
            .FirstOrDefault();
    }

    /// <summary>Summarizes the stage without selecting a policy for smoke runs.</summary>
    /// <param name="smoke">Whether to skip selection.</param>
    /// <param name="games">Completed games.</param>
    /// <param name="overshoot">Excess eligible turns in the final shard.</param>
    /// <param name="bytes">Compressed shard bytes.</param>
    /// <param name="seconds">Generation and export duration.</param>
    /// <param name="validationSeconds">Time spent validating shards.</param>
    /// <param name="timings">Replay measurements and shard index.</param>
    /// <returns>The serializable stage report.</returns>
    internal object Report(bool smoke, int games, long overshoot, long bytes, double seconds, double validationSeconds,
        object timings)
    {
        var selected = smoke ? null : Select();
        return new
        {
            games, overshoot, bytes, seconds, validationSeconds, timings,
            decisionsPerSecond = Eligible / seconds, retainedPairsPerHour = _all.Material * 3600 / seconds,
            hardRowsPerHour = _all.Material * 7200 / seconds,
            passes = _passes, forced = _forced, duplicateOrderings = _duplicates, skipped = Eligible - _all.Searched,
            boards = _boards, fullAuditBoards = _auditBoards, summedAuditMs = _auditMs, summedTopKMs = _topMs,
            bins = new[] { 0.005, 0.015, 0.03, 0.08 }, all = _all, phases = _phases, audit = _audit,
            policies = _policies, selected, fullSearch = !smoke && selected == null, _search.AuditProbability
        };
    }
}
