using System.Security.Cryptography;
using System.Text;

namespace GammonX.Mars.Training.Data;

internal sealed class DatasetWorkspace : IDisposable
{
    private readonly string _outputDirectory;
    private readonly Action<string> _report;
    private bool _preserveBackups;

    internal string DirectoryPath { get; }

    internal DatasetWorkspace(string outputPath, Action<string> report)
    {
        _outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        _report = report;
        var directory = Path.Combine(_outputDirectory, $".mars-dataset-{Guid.NewGuid():N}");
        DirectoryPath = Directory.CreateDirectory(directory).FullName;
    }

    public void Dispose()
    {
        if (_preserveBackups)
        {
            return;
        }

        try
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _report($"Could not clean scratch directory '{DirectoryPath}': {exception.Message}");
        }
    }

    internal void PublishMerged(DatasetPaths staged, DatasetPaths output, Action checkDestination)
    {
        PublishFiles(CoreFiles(staged, output), checkDestination);
    }

    internal void PublishGenerated(DatasetPaths staged, DatasetPaths output, bool exploration, bool search)
    {
        var files = CoreFiles(staged, output);
        // A disabled sidecar still participates in backup and rollback.
        files.Add((exploration ? staged.Exploration : null, output.Exploration));
        files.Add((search ? staged.Search : null, output.Search));
        PublishFiles(files);
    }

    private static List<(string? Source, string Target)> CoreFiles(DatasetPaths staged, DatasetPaths output)
    {
        return [
            (staged.Training, output.Training),
            (staged.Validation, output.Validation),
            (staged.TrainingTrajectory, output.TrainingTrajectory),
            (staged.ValidationTrajectory, output.ValidationTrajectory),
            (staged.Games, output.Games)
        ];
    }

    private void PublishFiles(List<(string? Source, string Target)> files, Action? checkDestination = null)
    {
        if (files.Select(file => file.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
        {
            throw new IOException("The output path and one of its sidecars refer to the same file.");
        }

        // A set can overlap another set through a sidecar name. Lock the destination directory for publication.
        var directoryKey = _outputDirectory.ToUpperInvariant();
        var mutexHash = SHA256.HashData(Encoding.UTF8.GetBytes(directoryKey));
        using var mutex = new Mutex(false, $"GammonX.Mars.Training.{Convert.ToHexString(mutexHash)}");
        try
        {
            mutex.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // The abandoned mutex is acquired by this thread.
        }

        try
        {
            checkDestination?.Invoke();
            ReplaceFiles(files);
        }
        finally
        {
            mutex.ReleaseMutex();
        }

        foreach (var (source, target) in files)
        {
            if (source is not null)
            {
                _report($"Written: {target}");
            }
        }
    }

    private void ReplaceFiles(List<(string? Source, string Target)> files)
    {
        var backupDirectory = Path.Combine(DirectoryPath, "backups");
        Directory.CreateDirectory(backupDirectory);
        var backups = new string?[files.Count];
        var published = 0;
        try
        {
            for (var index = 0; index < files.Count; index++)
            {
                var (source, target) = files[index];
                if (File.Exists(target))
                {
                    var backup = Path.Combine(backupDirectory, Path.GetFileName(target));
                    File.Move(target, backup);
                    backups[index] = backup;
                }

                if (source is not null)
                {
                    File.Move(source, target);
                }

                published++;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var recoveryErrors = new List<Exception>();
            for (var index = Math.Min(published, files.Count - 1); index >= 0; index--)
            {
                try
                {
                    var (source, target) = files[index];
                    if (index < published && source is not null)
                    {
                        File.Delete(target);
                    }

                    if (backups[index] is { } backup)
                    {
                        File.Move(backup, target);
                    }
                }
                catch (Exception recoveryError) when (recoveryError is IOException or UnauthorizedAccessException)
                {
                    recoveryErrors.Add(recoveryError);
                }
            }

            if (recoveryErrors.Count > 0)
            {
                _preserveBackups = true;
                recoveryErrors.Insert(0, exception);
                throw new IOException($"Could not restore all output files. Recover the backups from '{backupDirectory}'.",
                    new AggregateException(recoveryErrors));
            }

            throw;
        }
    }
}
