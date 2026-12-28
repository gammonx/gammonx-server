namespace GammonX.Mars.Training.Batch;

/// <summary>Hyperparameters shared across search students.</summary>
/// <param name="EpochsMax">Maximum epochs.</param>
/// <param name="BatchSize">Even batch size.</param>
/// <param name="LearningRate">Initial AdamW learning rate.</param>
/// <param name="EarlyStoppingPatience">Validation patience.</param>
/// <param name="MinimumDelta">Minimum BCE improvement.</param>
internal sealed record TrialTraining(int EpochsMax, int BatchSize, float LearningRate, int EarlyStoppingPatience, float MinimumDelta);

/// <summary>Fixed screen size for each distinct student.</summary>
/// <param name="ScreenHardGames">Number of independent Hard games.</param>
internal sealed record TrialEvaluation(int ScreenHardGames);

/// <summary>Names a single trial on a frozen training recipe.</summary>
/// <param name="Recipe">Dataset subdirectory.</param>
/// <param name="Name">Portable label for the student.</param>
/// <param name="ImportRun">Optional directory of a separately sealed dataset run.</param>
/// <param name="Exercise">Use the last distinct checkpoint to exercise the match path if epoch zero wins.</param>
/// <param name="PauseAfter">Optional controlled interruption after an epoch.</param>
internal sealed record TrialRequest(string Recipe, string Name, string? ImportRun, bool Exercise, int? PauseAfter)
{
    /// <summary>Parses the additional arguments for a trial.</summary>
    /// <param name="args">Ordered arguments following the stage.</param>
    /// <returns>The requested dataset and isolated trial label.</returns>
    internal static TrialRequest Parse(string[] args)
    {
        if (args is not ["--recipe", var recipe, "--name", var name, .. var remaining] ||
            recipe is not ("random" or "hard" or "mixed") || name.Length is 0 or > 64 ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
        {
            throw new ArgumentException("Expected --recipe random|hard|mixed --name LABEL.");
        }

        string? import = null;
        if (remaining is ["--import-run", var path, .. var tail])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            import = Path.GetFullPath(path);
            remaining = tail;
        }

        bool exercise = remaining.FirstOrDefault() == "--exercise";
        if (exercise)
        {
            remaining = remaining[1..];
        }

        int? pause = null;
        if (remaining is ["--pause-after", var number] && int.TryParse(number, out int epoch) && epoch >= 0)
        {
            pause = epoch;
        }
        else if (remaining.Length != 0)
        {
            throw new ArgumentException("Unexpected trial arguments.");
        }

        return new TrialRequest(recipe, name, import, exercise, pause);
    }
}
