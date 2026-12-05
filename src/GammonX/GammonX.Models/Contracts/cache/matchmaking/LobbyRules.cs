namespace GammonX.Models.Contracts;

/// <summary>Matchmaking timing shared by the admission and pairing providers.</summary>
public static class LobbyRules
{
    /// <summary>Maximum time a pending ticket can go without a successful poll.</summary>
    public static readonly TimeSpan Inactivity = TimeSpan.FromSeconds(30);

    /// <summary>Maximum pre-start lifetime of a published lobby.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Minimum time a ranked ticket waits for a human opponent before it is paired with a bot.</summary>
    public static readonly TimeSpan RankedBotGrace = TimeSpan.FromSeconds(5);

    /// <summary>Checks both players' ranked rating windows at the pairing instant.</summary>
    /// <param name="firstRating">First player's rating.</param>
    /// <param name="firstEnqueued">First admission time.</param>
    /// <param name="secondRating">Second player's rating.</param>
    /// <param name="secondEnqueued">Second admission time.</param>
    /// <param name="now">Current UTC instant.</param>
    /// <returns>True if both windows admit the opponent.</returns>
    public static bool Eligible(double firstRating, DateTimeOffset firstEnqueued, double secondRating, DateTimeOffset secondEnqueued, DateTimeOffset now)
    {
        var wait = now - (firstEnqueued > secondEnqueued ? firstEnqueued : secondEnqueued);
        // we increase the rating gap window by wait time
        var window = wait.TotalSeconds switch { < 5 => 50, < 15 => 100, < 30 => 200, _ => 400 };
        return Math.Abs(firstRating - secondRating) <= window;
    }
}
