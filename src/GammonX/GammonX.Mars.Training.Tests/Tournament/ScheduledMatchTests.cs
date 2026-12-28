using GammonX.Mars.Training.Tournament;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Tests.Tournament;

/// <summary>Verifies fixed independent schedules and confidence interval requirements.</summary>
public sealed class ScheduledMatchTests
{
    /// <summary>Rejects missing, repeated, miscolored or discarded observations.</summary>
    [Fact]
    public void OnlyCompleteSchedulesScore()
    {
        var result = new TournamentGameResult(GameResult.Single, 40, false);
        var games = Enumerable.Range(0, 100).Select(i => new ScheduledGame(i, i % 2 == 0, result)).ToArray();

        var (match, equity) = ScheduledMatch.Score(games, 100, "a", "b");

        Assert.Equal(0, match.ModelATotalPoints);
        Assert.Equal(100, match.ModelASquaredPoints);
        Assert.True(equity.LowerBound < 0 && equity.UpperBound > 0);
        Assert.Throws<InvalidDataException>(() => ScheduledMatch.Score(games[..99], 100, "a", "b"));
        games[0] = games[2];
        Assert.Throws<InvalidDataException>(() => ScheduledMatch.Score(games, 100, "a", "b"));
        games[0] = new ScheduledGame(0, false, result);
        Assert.Throws<InvalidDataException>(() => ScheduledMatch.Score(games, 100, "a", "b"));
        games[0] = new ScheduledGame(0, true, result with { Discarded = true });
        Assert.Throws<InvalidDataException>(() => ScheduledMatch.Score(games, 100, "a", "b"));
    }

    /// <summary>Rejects zero variance even with enough games.</summary>
    [Fact]
    public void RequiresFiniteNonzeroInterval()
    {
        var result = new TournamentGameResult(GameResult.Draw, 40, false);
        var games = Enumerable.Range(0, 100).Select(i => new ScheduledGame(i, i % 2 == 0, result)).ToArray();

        Assert.Throws<InvalidDataException>(() => ScheduledMatch.Score(games, 100, "a", "b"));
    }
}
