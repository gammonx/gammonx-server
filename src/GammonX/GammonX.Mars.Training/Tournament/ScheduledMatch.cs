using GammonX.Engine.Services;
using GammonX.Mars.Training.Data;
using GammonX.Mars.Training.Generator;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Tournament;

/// <summary>One completed game in the predeclared schedule.</summary>
/// <param name="Ordinal">Zero-based game index.</param>
/// <param name="White">Whether the challenger played White.</param>
/// <param name="Result">White's result and turn count.</param>
internal sealed record ScheduledGame(int Ordinal, bool White, TournamentGameResult Result);

/// <summary>Runs independent games and refuses to score a partial or invalid schedule.</summary>
internal static class ScheduledMatch
{
    /// <summary>Checks a complete schedule and constructs the standard Mars score.</summary>
    /// <param name="games">Games in ordinal order.</param>
    /// <param name="expected">Fixed number of games.</param>
    /// <param name="a">Challenger label.</param>
    /// <param name="b">Opponent label.</param>
    /// <returns>The scored match and point-equity interval.</returns>
    internal static (TournamentResult Result, TournamentEquityStatistics Equity) Score(
        IReadOnlyList<ScheduledGame> games, int expected, string a, string b)
    {
        if (games.Count != expected || expected < 100)
        {
            throw new InvalidDataException("Incomplete or undersized schedule.");
        }

        var score = new TournamentScore();
        for (int i = 0; i < expected; i++)
        {
            var game = games[i];
            if (game.Ordinal != i || game.White != (i % 2 == 0) || game.Result.Discarded ||
                game.Result.WhiteResult == GameResult.Unknown || game.Result.TurnCount <= 0)
            {
                throw new InvalidDataException($"Invalid game at ordinal {i}.");
            }

            score.RecordResult(game.Result, game.White);
        }

        var result = new TournamentResult(a, b, expected, score.ModelAWins, score.ModelBWins, score.Draws,
            score.Discarded, (double)score.TotalTurns / expected, score.ModelATotalPoints, score.ModelASquaredPoints)
        {
            ModelAGammonWins = score.ModelAGammonWins,
            ModelABackgammonWins = score.ModelABackgammonWins,
            ModelBGammonWins = score.ModelBGammonWins,
            ModelBBackgammonWins = score.ModelBBackgammonWins
        };
        var equity = TournamentRunner.ComputePointEquity(result.CompletedGames, result.ModelATotalPoints, result.ModelASquaredPoints);
        if (equity.LowerBound is not double lo || equity.UpperBound is not double hi ||
            !double.IsFinite(lo) || !double.IsFinite(hi) || lo >= hi)
        {
            throw new InvalidDataException("Undefined point-equity confidence interval.");
        }

        return (result, equity);
    }

    /// <summary>Persists completed games and verifies their identity on restart.</summary>
    /// <param name="folder">Dedicated match directory.</param>
    /// <param name="a">Challenger.</param>
    /// <param name="b">Opponent, or null for WildBG.</param>
    /// <param name="opponent">Opponent hash or verified service image ID.</param>
    /// <param name="expected">Predeclared game count.</param>
    /// <param name="seed">Dice seed for model matches.</param>
    /// <param name="token">Cancels play.</param>
    /// <returns>Machine-readable match summary including scoring inputs and verdict.</returns>
    internal static async Task<object> RunAsync(string folder, TournamentEntry a, TournamentEntry? b,
        string opponent, int expected, int seed, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var digest = BatchFiles.Digest(a.Path!);
        if (expected < 100 || digest == opponent || string.IsNullOrWhiteSpace(opponent))
        {
            throw new InvalidDataException("Invalid match size or duplicate opponent.");
        }

        string dice = b == null ? "Independent service games" : "Independent RolloutDice per ordinal";
        var schedule = new { digest, opponent, expected, seed, dice, depth = a.Level.ToString() };
        BatchFiles.Pin(folder, "schedule.json", schedule);
        var opening = PositionId.Encode(BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(), true);
        var games = new List<ScheduledGame>(expected);
        for (int i = 0; i < expected; i++)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, $"game-{i:D7}.json");
            if (!File.Exists(path))
            {
                var stream = new RolloutDice(seed, opening, i);
                var outcome = await TournamentRunner.PlayScheduledAsync(a, b, i, stream, token);
                var game = new ScheduledGame(i, i % 2 == 0, outcome);
                BatchFiles.Save(path, game);
            }

            var item = BatchFiles.Load<ScheduledGame>(path);
            if (item.Ordinal != i || item.Result.Discarded)
            {
                throw new InvalidDataException("Invalid or discarded game. Schedule cannot be extended.");
            }

            games.Add(item);
            if ((i + 1) % 100 == 0)
            {
                Console.WriteLine($"Scored {i + 1}/{expected}");
            }
        }

        var (result, equity) = Score(games, expected, digest, opponent);
        var verdict = TournamentRunner.DetermineVerdict(result, equity);
        return new { schedule, result, equity, verdict };
    }
}
