using GammonX.Mars.NN.Models;

namespace GammonX.Mars.NN.Services;

/// <summary>
/// Approximates cubeful match winning chances with Janowski's cube efficiency: a blend of the dead-cube (cubeless)
/// equity and a fully live cube.
/// </summary>
/// <remarks>
/// <para>
/// <c>cubeful = (1 − x) · dead + x · live</c>. With a fully live cube, a player cashes as soon as the win probability
/// reaches the opponent's take point, so the live equity runs linearly between the two cash points and is flat
/// outside them. Cube ownership decides which cash points exist: an owned cube can only be cashed by its owner.
/// </para>
/// <para>
/// The take points come from the match equity table (dead cube, without gammons and without the value of a recube),
/// and the live part ignores gammons; the dead part keeps them. The efficiency <c>x</c> is a constant (Rick Janowski,
/// "Take-Points in Money Games"). See <c>docs/match-analysis.md</c>.
/// </para>
/// </remarks>
public static class CubefulEquityCalculator
{
    /// <summary>
    /// Gets the default cube efficiency, the share of a fully live cube in the cubeful equity.
    /// </summary>
    public const double DefaultCubeEfficiency = 0.68;

    // below this width the cash points meet and the live equity is a step
    private const double MinimumWindow = 1e-9;

    /// <summary>
    /// Calculates the cubeful match winning chance of a player from the dead-cube equity and the win probability.
    /// </summary>
    /// <param name="deadEquity">The player's cubeless match winning chance at the given cube.</param>
    /// <param name="winProbability">The player's cubeless probability to win the game.</param>
    /// <param name="pointsAway">The points the player still needs.</param>
    /// <param name="pointsAwayOpp">The points the opponent still needs.</param>
    /// <param name="cubeValue">The cube value of the position.</param>
    /// <param name="ownership">Who may double next.</param>
    /// <param name="cubeEfficiency">The share of a fully live cube, between 0 and 1.</param>
    /// <returns>The player's cubeful match winning chance.</returns>
    public static double CalculateEquity(
        double deadEquity,
        double winProbability,
        int pointsAway,
        int pointsAwayOpp,
        int cubeValue,
        CubeOwnership ownership,
        double cubeEfficiency = DefaultCubeEfficiency)
    {
        if (cubeEfficiency is < 0d or > 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(cubeEfficiency), cubeEfficiency, "Expected a cube efficiency between 0 and 1.");
        }

        var liveEquity = CalculateLiveEquity(winProbability, pointsAway, pointsAwayOpp, cubeValue, ownership);
        return (1d - cubeEfficiency) * deadEquity + cubeEfficiency * liveEquity;
    }

    /// <summary>
    /// Calculates the match winning chance of a player with a fully live cube.
    /// </summary>
    /// <param name="winProbability">The player's cubeless probability to win the game.</param>
    /// <param name="pointsAway">The points the player still needs.</param>
    /// <param name="pointsAwayOpp">The points the opponent still needs.</param>
    /// <param name="cubeValue">The cube value of the position.</param>
    /// <param name="ownership">Who may double next.</param>
    /// <returns>The player's live-cube match winning chance.</returns>
    public static double CalculateLiveEquity(
        double winProbability,
        int pointsAway,
        int pointsAwayOpp,
        int cubeValue,
        CubeOwnership ownership)
    {
        var win = MatchEquityCalculator.GetMET(pointsAway - cubeValue, pointsAwayOpp);
        var lose = MatchEquityCalculator.GetMET(pointsAway, pointsAwayOpp - cubeValue);

        // the player cashes at the opponent's take point; the opponent cashes at the player's take point
        var playerCashPoint = 1d - CalculateTakePoint(pointsAwayOpp, pointsAway, cubeValue);
        var opponentCashPoint = CalculateTakePoint(pointsAway, pointsAwayOpp, cubeValue);

        var low = ownership == CubeOwnership.Player ? 0d : opponentCashPoint;
        var high = ownership == CubeOwnership.Opponent ? 1d : playerCashPoint;

        if (winProbability <= low)
        {
            return lose;
        }

        if (winProbability >= high)
        {
            return win;
        }

        var window = high - low;
        if (window < MinimumWindow)
        {
            return lose;
        }

        return lose + (winProbability - low) / window * (win - lose);
    }

    /// <summary>
    /// Calculates the minimum game winning probability at which a player should take a double.
    /// </summary>
    /// <param name="takerAway">The points the taker still needs.</param>
    /// <param name="doublerAway">The points the doubler still needs.</param>
    /// <param name="cubeValue">The cube value before the double.</param>
    /// <returns>The dead-cube take point between 0 and 1.</returns>
    public static double CalculateTakePoint(int takerAway, int doublerAway, int cubeValue)
    {
        var pass = MatchEquityCalculator.GetMET(takerAway, doublerAway - cubeValue);
        var winDoubled = MatchEquityCalculator.GetMET(takerAway - 2 * cubeValue, doublerAway);
        var loseDoubled = MatchEquityCalculator.GetMET(takerAway, doublerAway - 2 * cubeValue);

        var range = winDoubled - loseDoubled;
        if (range <= 0d)
        {
            return 0d;
        }

        return Math.Clamp((pass - loseDoubled) / range, 0d, 1d);
    }
}
