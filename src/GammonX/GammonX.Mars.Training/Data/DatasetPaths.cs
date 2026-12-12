namespace GammonX.Mars.Training.Data;

internal sealed class DatasetPaths(string training)
{
    internal string Training { get; } = Path.GetFullPath(training);
    internal string Validation => Path.ChangeExtension(Training, ".val.csv");
    internal string TrainingTrajectory => Path.ChangeExtension(Training, ".trajectory.csv");
    internal string ValidationTrajectory => Path.ChangeExtension(Validation, ".trajectory.csv");
    internal string Games => Path.ChangeExtension(Training, ".games.csv");
    internal string Exploration => Path.ChangeExtension(Training, ".exploration.csv");
    internal string Search => Path.ChangeExtension(Training, ".search.csv");

    internal static string GetInputGamesPath(string csvPath)
    {
        var fullPath = Path.GetFullPath(csvPath);
        var fileName = Path.GetFileNameWithoutExtension(fullPath);
        if (fileName.EndsWith(".val", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[..^4];
        }

        return Path.Combine(Path.GetDirectoryName(fullPath)!, $"{fileName}.games.csv");
    }
}
