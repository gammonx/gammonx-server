using System.Text.Json;

using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Generator;

namespace GammonX.Mars.Training.Data;

/// <summary>Pins input and executable identities across restarts.</summary>
/// <param name="PlanHash">Plan digest.</param>
/// <param name="ModelHash">Weights digest.</param>
/// <param name="MetadataHash">Metadata digest.</param>
/// <param name="BinaryHash">Executable digest.</param>
/// <param name="Revision">Training assembly revision.</param>
/// <param name="Host">Execution host.</param>
/// <param name="StartedUtc">Initial run start in UTC.</param>
internal sealed record SearchRunManifest(string PlanHash, string ModelHash, string MetadataHash, string BinaryHash,
    string Revision, string Host, DateTimeOffset StartedUtc);

/// <summary>Publishes batch artifacts and checks run identity.</summary>
internal static class BatchFiles
{
    /// <summary>Hashes an input or sealed artifact.</summary>
    /// <param name="path">File to hash.</param>
    /// <returns>Uppercase SHA-256 hex digest.</returns>
    internal static string Digest(string path)
    {
        return RolloutSample.HashFile(path);
    }

    /// <summary>Publishes JSON by replacing the destination in its own directory.</summary>
    /// <param name="path">Destination path.</param>
    /// <param name="value">Data to persist.</param>
    /// <typeparam name="T">Artifact type.</typeparam>
    internal static void Save<T>(string path, T value)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, SearchBatchPlan.Json));
        File.Move(temp, path, true);
    }

    /// <summary>Deserializes a batch artifact.</summary>
    /// <param name="path">File to read.</param>
    /// <returns>The saved value.</returns>
    /// <typeparam name="T">Artifact type.</typeparam>
    internal static T Load<T>(string path)
    {
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), SearchBatchPlan.Json)
            ?? throw new InvalidDataException($"Empty file: {path}");
    }

    /// <summary>Initializes a locked directory or verifies the existing manifest.</summary>
    /// <param name="folder">Locked run directory.</param>
    /// <param name="expected">Current inputs and executable.</param>
    /// <returns>Original manifest including the initial start time.</returns>
    internal static SearchRunManifest Bind(string folder, SearchRunManifest expected)
    {
        var path = Path.Combine(folder, "manifest.json");
        if (!File.Exists(path))
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any(p => Path.GetFileName(p) != ".run.lock"))
            {
                throw new InvalidDataException("Refusing unrecognized run directory.");
            }

            Save(path, expected);
            return expected;
        }

        var previous = Load<SearchRunManifest>(path);
        if (previous != (expected with { StartedUtc = previous.StartedUtc }))
        {
            throw new InvalidDataException("Run identity changed. Use a new run directory.");
        }

        return previous;
    }
}
