using System.Text.Json;

using GammonX.Mars.NN.Models;
using GammonX.Mars.Training.Batch;
using GammonX.Mars.Training.Generator;
using GammonX.Mars.Training.Sidecars;

namespace GammonX.Mars.Training.Data;

/// <summary>One exportable row and its independent provenance.</summary>
/// <param name="Source">Training or holdout pool.</param>
/// <param name="Decision">Seed stream, game and turn.</param>
/// <param name="Id">Next-roller position ID.</param>
/// <param name="Role">A or B for pairs, otherwise single.</param>
/// <param name="Margin">Teacher regret for a pair.</param>
/// <param name="Position">Mover features and raw prediction.</param>
/// <param name="Target">Five cumulative labels.</param>
internal sealed record SearchRow(string Source, string Decision, string Id, string Role, double Margin,
    TrajectoryPosition Position, float[] Target);

/// <summary>Uses the established CSV boundary and verifies the actual training reader's output.</summary>
internal static class SearchExport
{
    /// <summary>Writes rows in supplied order with a separate zero-based mapping.</summary>
    /// <param name="path">CSV destination.</param>
    /// <param name="rows">Rows to export.</param>
    /// <param name="token">Cancels a long export.</param>
    internal static void Write(string path, IReadOnlyList<SearchRow> rows, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var writer = new StreamWriter(path))
        using (var map = new StreamWriter(path + ".jsonl"))
        {
            writer.WriteLine(TrainingCsvWriter.GetHeader(5, 216));
            var unique = new HashSet<string>();
            for (int index = 0; index < rows.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[index];
                if (!unique.Add(row.Id))
                {
                    throw new InvalidDataException($"Repeated export position {row.Id}");
                }

                var sample = new TrainingDataRow(Guid.Empty, row.Position, row.Target);
                TrainingCsvWriter.WriteRow(writer, sample, 5, 216);
                writer.WriteLine();
                var link = new
                {
                    index, row.Source, row.Decision, row.Id, row.Role, row.Margin,
                    pair = row.Role == "single" ? null : row.Decision
                };
                map.WriteLine(JsonSerializer.Serialize(link, SearchBatchPlan.Json));
            }
        }

        string binary = path + ".check.bin";
        try
        {
            var (width, count, _) = BinaryBatchEnumerator.ScanCsvAndConvertToBinary(path, binary, 5);
            if (width != 216 || count != rows.Count)
            {
                throw new InvalidDataException("Unexpected CSV dimensions.");
            }

            using var reader = new BinaryReader(File.OpenRead(binary));
            var labels = new float[5];
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                foreach (float feature in row.Position.Features)
                {
                    float value = reader.ReadSingle();
                    if (!float.IsFinite(value) || Math.Abs(value - feature) > 5.1e-6 * Math.Max(1, Math.Abs(feature)))
                    {
                        throw new InvalidDataException("Feature round trip failed.");
                    }
                }

                for (int i = 0; i < labels.Length; i++)
                {
                    labels[i] = reader.ReadSingle();
                    if (Math.Abs(labels[i] - row.Target[i]) > 5.1e-7)
                    {
                        throw new InvalidDataException("Label round trip failed.");
                    }
                }

                if (!GameOutcomeConstraintValidator.Validate(labels, 1.1e-6).IsValid ||
                    Math.Abs(RolloutPositionResult.Equity(labels) - RolloutPositionResult.Equity(row.Target)) > 1e-5)
                {
                    throw new InvalidDataException("Invalid cumulative labels or round-trip equity.");
                }
            }
        }
        finally
        {
            File.Delete(binary);
        }
    }
}
