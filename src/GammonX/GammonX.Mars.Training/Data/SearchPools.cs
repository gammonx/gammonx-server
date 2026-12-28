using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;

namespace GammonX.Mars.Training.Data;

/// <summary>Reserves holdouts before accepting unique training boards or complete pairs.</summary>
/// <param name="policy">Material disagreement and agreement thresholds.</param>
/// <param name="seed">Independent uniform candidate draw seed.</param>
internal sealed class SearchPools(SearchPolicyOptions policy, int seed)
{
    private readonly HashSet<string> _reserved = [];
    private readonly HashSet<string> _decisions = [];
    private readonly HashSet<string> _used = [];
    private readonly HashSet<string> _accepted = [];
    private readonly Random _sample = new(seed);

    /// <summary>Gets retained rows grouped by source. Hard siblings stay adjacent.</summary>
    internal Dictionary<string, List<SearchRow>> Rows { get; } = new()
    {
        ["validation"] = [], ["random"] = [], ["hard"] = [], ["agreement"] = [], ["replay"] = []
    };

    /// <summary>Gets filtering counts by reason and stream.</summary>
    internal Dictionary<string, int> Counts { get; } = [];

    /// <summary>Gets the accepted benchmark size.</summary>
    internal int Benchmark { get; private set; }

    /// <summary>Reserves a full holdout decision against subsequent splits.</summary>
    /// <param name="stream">Validation or benchmark stream.</param>
    /// <param name="d">All evaluated legal moves.</param>
    /// <returns>Whether the decision was retained.</returns>
    internal bool Holdout(string stream, SearchDecision d)
    {
        if (d.Reason != "audit" || d.Candidates.Length != d.Legal || d.Legal < 2)
        {
            throw new InvalidDataException("Incomplete holdout.");
        }

        var choice = d.Candidates[_sample.Next(d.Legal)];
        var key = Key(d.Before, d.Roll);
        Count($"{stream}.{d.Phase}.seen");
        if (_decisions.Contains(key) || d.Candidates.Any(c => _reserved.Contains(c.Id)))
        {
            Count($"{stream}.overlap");
            return false;
        }

        _decisions.Add(key);
        foreach (var c in d.Candidates)
        {
            _reserved.Add(c.Id);
        }

        if (stream == "validation")
        {
            Rows[stream].Add(Row(stream, stream, d, choice));
        }
        else
        {
            Benchmark++;
        }

        Count($"{stream}.{d.Phase}.kept");
        return true;
    }

    /// <summary>Samples full audits uniformly and admits selective examples only as complete units.</summary>
    /// <param name="stream">Source stream.</param>
    /// <param name="d">Eligible decision.</param>
    internal void Train(string stream, SearchDecision d)
    {
        Count($"{stream}.{d.Phase}.seen");
        if (d.Candidates.Length == 0)
        {
            Count("skipped");
            return;
        }

        var a = d.Candidates[0];
        string key = Key(d.Before, d.Roll);
        if (d.Reason == "audit")
        {
            // Reserve a random choice before any disagreement test to avoid selection bias.
            var random = d.Candidates[_sample.Next(d.Legal)];
            if (Accept(key, random.Id))
            {
                Rows["random"].Add(Row("random", stream, d, random));
            }
        }
        else if (d.Winner != 0 && d.Regret >= policy.HardMin)
        {
            var b = d.Candidates[d.Winner];
            if (Accept(key, a.Id, b.Id))
            {
                Rows["hard"].Add(Row("hard", stream, d, a, "A"));
                Rows["hard"].Add(Row("hard", stream, d, b, "B"));
            }
        }
        else if (d.Winner == 0 && Math.Abs(a.Expert - a.Hard) >= policy.AgreementDeltaMin)
        {
            if (Accept(key, a.Id))
            {
                Rows["agreement"].Add(Row("agreement", stream, d, a));
            }
        }
        else
        {
            Count("belowThreshold");
        }
    }

    /// <summary>Admits TD labels only after the source game is complete.</summary>
    /// <param name="game">Game ordinal in the replay stream.</param>
    /// <param name="turn">Labeled turn with stable board IDs.</param>
    internal void Replay(int game, ReplayTurn turn)
    {
        Count("replay.seen");
        if (Accept(Key(turn.Before, turn.Roll), turn.Id))
        {
            var decision = $"replay/{game}/{turn.Position.TurnIndex + 1}";
            var row = new SearchRow("replay", decision, turn.Id, "single", 0, turn.Position, turn.Target);
            Rows["replay"].Add(row);
        }
    }

    /// <summary>Computes the largest common multiple of forty for the three recipes.</summary>
    /// <param name="goal">Requested upper bound.</param>
    /// <returns>Feasible rows before applying the publication minimum.</returns>
    internal int CommonSize(int goal)
    {
        long[] bounds = [goal, Rows["hard"].Count, Rows["random"].Count,
            Rows["agreement"].Count * 100L / 15, Rows["replay"].Count * 4L];
        return (int)(bounds.Min() / 40 * 40);
    }

    private bool Accept(string key, string id, string? sibling = null)
    {
        if (_decisions.Contains(key) || _reserved.Contains(id) || sibling != null && _reserved.Contains(sibling))
        {
            Count("holdoutOverlap");
            return false;
        }

        if (_accepted.Contains(key) || _used.Contains(id) || sibling != null && (_used.Contains(sibling) || sibling == id))
        {
            Count("duplicate");
            return false;
        }

        _accepted.Add(key);
        _used.Add(id);
        if (sibling != null)
        {
            _used.Add(sibling);
        }

        return true;
    }

    private void Count(string key)
    {
        Counts[key] = Counts.GetValueOrDefault(key) + 1;
    }

    private static string Key(string id, int[] roll)
    {
        return $"{id}/{string.Concat(roll.Order())}";
    }

    private static SearchRow Row(string source, string stream, SearchDecision d, SearchCandidate c, string role = "single")
    {
        var position = new TrajectoryPosition(d.Turn - 1, d.White, c.Features, c.Raw, c.Terminal);
        return new SearchRow(source, $"{stream}/{d.Game}/{d.Turn}", c.Id, role, role == "single" ? 0 : d.Regret,
            position, c.Target);
    }
}
