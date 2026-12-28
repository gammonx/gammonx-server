using System.Text.Json;

using GammonX.Mars.Training.Batch;

namespace GammonX.Mars.Training.Data;

/// <summary>Binds a frozen dataset to one teacher, plan and verified set of relative paths.</summary>
/// <param name="Teacher">Checkpoint hash.</param>
/// <param name="Metadata">Checkpoint metadata hash.</param>
/// <param name="Rows">Common training row count, zero on shortfall.</param>
/// <param name="Validation">Validation row count.</param>
/// <param name="Benchmark">Benchmark decision count.</param>
/// <param name="Files">SHA-256 digests relative to the preparation directory.</param>
/// <param name="Quality">Per-source and per-split accounting.</param>
internal sealed record DatasetManifest(string Teacher, string Metadata, int Rows, int Validation, int Benchmark,
    Dictionary<string, string> Files, JsonElement Quality)
{
    /// <summary>Checks the completion chain and every referenced file before reuse.</summary>
    /// <param name="directory">Preparation directory.</param>
    /// <returns>The verified manifest.</returns>
    internal static DatasetManifest Open(string directory)
    {
        var report = Path.Combine(directory, "prepare.json");
        var path = Path.Combine(directory, "datasets.json");
        if (BatchFiles.Load<string>(Path.Combine(directory, "done.json")) != BatchFiles.Digest(report) ||
            BatchFiles.Load<JsonElement>(report).GetProperty("datasets").GetString() != BatchFiles.Digest(path))
        {
            throw new InvalidDataException("Dataset manifest changed.");
        }

        var data = BatchFiles.Load<DatasetManifest>(path);
        foreach (var (relative, digest) in data.Files)
        {
            string file = Resolve(directory, relative);
            if (BatchFiles.Digest(file) != digest)
            {
                throw new InvalidDataException($"Changed dataset artifact: {relative}");
            }
        }

        return data;
    }

    /// <summary>Resolves a portable manifest entry without allowing links or parent traversal.</summary>
    /// <param name="directory">Trusted root.</param>
    /// <param name="name">Relative path in the manifest.</param>
    /// <returns>The contained absolute filename.</returns>
    internal static string Resolve(string directory, string name)
    {
        var path = Path.GetFullPath(directory);
        foreach (string part in name.Replace('\\', '/').Split('/'))
        {
            if (part is "" or "." or ".." || part.Contains(':') || Path.IsPathRooted(part))
            {
                throw new InvalidDataException("Expected a relative artifact path.");
            }

            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Linked artifacts are not supported.");
            }
        }

        return path;
    }
}
