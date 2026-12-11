using System.Text;

namespace GammonX.Mars.Training.Data;

internal static class DatasetMerger
{
    private static readonly IComparer<GameRow> GameIdOrder = Comparer<GameRow>.Create(CompareGameRows);
    private static readonly IComparer<GameRow> InputOrder = Comparer<GameRow>.Create((left, right) => left.Ordinal.CompareTo(right.Ordinal));

    internal static void Merge(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        int labelCount,
        int featureCount,
        int seed,
        Action<string> report,
        long bufferBytes = DatasetRowSorter.DefaultBufferBytes,
        int fanIn = DatasetRowSorter.DefaultFanIn)
    {
        var output = new DatasetPaths(outputPath);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var inputs = inputPaths.Select(Path.GetFullPath).ToHashSet(pathComparer);
        var includesTraining = inputs.Contains(output.Training);
        var includesValidation = inputs.Contains(output.Validation);
        var sibling = includesTraining ? output.Validation : output.Training;

        void CheckDestination()
        {
            if (includesTraining != includesValidation && File.Exists(sibling))
            {
                throw new IOException($"In-place merge would overwrite '{sibling}'. Include it as an input or choose a different output basename.");
            }
        }

        CheckDestination();
        using var workspace = new DatasetWorkspace(outputPath, report);
        var stagedPath = Path.Combine(workspace.DirectoryPath, "dataset.csv");
        var staged = new DatasetPaths(stagedPath);
        var sorter = new DatasetRowSorter(workspace.DirectoryPath, seed, bufferBytes, fanIn);

        string? trainingHeader = null;
        foreach (var inputPath in inputPaths)
        {
            var rowsBefore = sorter.RowCount;
            trainingHeader = ReadInput(inputPath, labelCount, featureCount, trainingHeader, sorter);
            report($"  Read {sorter.RowCount - rowsBefore:N0} rows from {Path.GetFileName(inputPath)}");
        }

        if (sorter.RowCount == 0)
        {
            report("No rows loaded.");
            return;
        }

        if (!sorter.HasBothPartitions)
        {
            report("The stable validation split produced an empty partition. Use more games or a different validation split seed.");
            return;
        }

        report($"Train={sorter.TrainingCount:N0}  Validation={sorter.ValidationCount:N0}  Seed={seed}");
        report("Writing CSV files...");
        sorter.Write(staged, trainingHeader!, encoding: Encoding.UTF8);

        var metadataPaths = inputPaths.Select(DatasetPaths.GetInputGamesPath).Distinct(StringComparer.OrdinalIgnoreCase);
        MergeGameMetadata(metadataPaths, staged.Games, workspace.DirectoryPath, bufferBytes, fanIn, report);
        workspace.PublishMerged(staged, output, CheckDestination);

        report("Complete.");
    }

    private static string ReadInput(string path, int labelCount, int featureCount, string? previousHeader, DatasetRowSorter sorter)
    {
        var trajectoryPath = Path.ChangeExtension(path, ".trajectory.csv");
        using var training = new StreamReader(path);
        using var trajectory = new StreamReader(trajectoryPath);
        var header = training.ReadLine();
        if (string.IsNullOrEmpty(header))
        {
            throw new InvalidDataException($"Training CSV '{path}' has no header.");
        }

        WellKnownCsvHeaders.ValidateTrainingHeader(header, labelCount, featureCount);
        if (previousHeader is not null && !string.Equals(header, previousHeader, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Header mismatch: '{path}' does not match the first input file.");
        }

        if (trajectory.ReadLine() != WellKnownCsvHeaders.TrajectorySidecarHeader)
        {
            throw new InvalidDataException($"Unexpected trajectory header in '{trajectoryPath}'.");
        }

        var trainingLineNumber = 1L;
        var trajectoryLineNumber = 1L;
        while (true)
        {
            var trainingLine = ReadNonemptyLine(training, ref trainingLineNumber);
            var trajectoryLine = ReadNonemptyLine(trajectory, ref trajectoryLineNumber);
            if (trainingLine is null && trajectoryLine is null)
            {
                return header;
            }

            if (trainingLine is null || trajectoryLine is null)
            {
                throw new InvalidDataException($"Trajectory row count mismatch for '{path}' at training line {trainingLineNumber:N0} and trajectory line {trajectoryLineNumber:N0}.");
            }

            if (trainingLine.AsSpan().Count(',') != featureCount + labelCount - 1)
            {
                throw new InvalidDataException($"Malformed training row {trainingLineNumber:N0} in '{path}'.");
            }

            var firstComma = trajectoryLine.IndexOf(',');
            if (firstComma < 0 || trajectoryLine.AsSpan().Count(',') != 8 ||
                !Guid.TryParse(trajectoryLine.AsSpan(0, firstComma), out var gameId))
            {
                throw new InvalidDataException($"Malformed trajectory row {trajectoryLineNumber:N0} in '{trajectoryPath}'.");
            }

            sorter.Add(gameId, trainingLine, trajectoryLine);
        }
    }

    private static string? ReadNonemptyLine(TextReader reader, ref long lineNumber)
    {
        string? line;
        do
        {
            lineNumber++;
            line = reader.ReadLine();
        } while (line is { Length: 0 });

        return line;
    }

    private static void MergeGameMetadata(
        IEnumerable<string> paths, string outputPath, string directory, long bufferBytes, int fanIn, Action<string> report)
    {
        var byGamePath = Path.Combine(directory, "game-ids");
        var byGame = new DiskSorter<GameRow>(byGamePath, GameIdOrder, WriteGameRow, ReadGameRow, bufferBytes, fanIn);
        var ordinal = 0L;
        foreach (var path in paths)
        {
            using var reader = new StreamReader(path);
            if (reader.ReadLine() != WellKnownCsvHeaders.GamesSidecarHeader)
            {
                throw new InvalidDataException($"Unexpected game metadata header in '{path}'.");
            }

            var lineNumber = 1L;
            while (reader.ReadLine() is { } line)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (line.AsSpan().Count(',') != 4)
                {
                    throw new InvalidDataException($"Malformed game metadata row {lineNumber:N0} in '{path}'.");
                }

                var row = new GameRow(ordinal++, line);
                byGame.Add(row, row.RetainedBytes);
            }
        }

        var byInputPath = Path.Combine(directory, "game-order");
        var byInput = new DiskSorter<GameRow>(byInputPath, InputOrder, WriteGameRow, ReadGameRow, bufferBytes, fanIn);
        string? previous = null;
        var duplicateCount = 0L;
        foreach (var row in byGame.ReadSorted())
        {
            if (previous is not null && SameGame(previous, row.Text))
            {
                duplicateCount++;
                continue;
            }

            byInput.Add(row, row.RetainedBytes);
            previous = row.Text;
        }

        if (duplicateCount > 0)
        {
            report($"Skipped {duplicateCount:N0} duplicate game metadata row(s).");
        }

        using var writer = new StreamWriter(outputPath, false, Encoding.UTF8);
        writer.WriteLine(WellKnownCsvHeaders.GamesSidecarHeader);
        foreach (var row in byInput.ReadSorted())
        {
            writer.WriteLine(row.Text);
        }
    }

    private static bool SameGame(string left, string right)
    {
        return GameId(left).Equals(GameId(right), StringComparison.OrdinalIgnoreCase);
    }

    private static ReadOnlySpan<char> GameId(string row)
    {
        return row.AsSpan(0, row.IndexOf(','));
    }

    private static int CompareGameRows(GameRow left, GameRow right)
    {
        var byId = GameId(left.Text).CompareTo(GameId(right.Text), StringComparison.OrdinalIgnoreCase);
        return byId != 0 ? byId : left.Ordinal.CompareTo(right.Ordinal);
    }

    private static GameRow ReadGameRow(BinaryReader reader)
    {
        return new GameRow(reader.ReadInt64(), reader.ReadString());
    }

    private static void WriteGameRow(BinaryWriter writer, GameRow row)
    {
        writer.Write(row.Ordinal);
        writer.Write(row.Text);
    }

    private readonly record struct GameRow(long Ordinal, string Text)
    {
        internal long RetainedBytes => 64L + 2L * Text.Length;
    }
}
