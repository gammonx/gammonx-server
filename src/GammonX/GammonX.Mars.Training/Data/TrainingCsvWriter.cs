using System.Globalization;

using GammonX.Mars.Training.Sidecars;
using GammonX.Models.Enums;

namespace GammonX.Mars.Training.Data;

public static class TrainingCsvWriter
{
    public static void Write(
        string path,
        GameModus modus,
        IReadOnlyList<TrainingDataRow> samples,
        int featureCount)
    {
        using var writer = new StreamWriter(path);

        var labelCount = WellKnownCsvHeaders.LabelCount(modus);
        writer.WriteLine(GetHeader(labelCount, featureCount));

        foreach (var sample in samples)
        {
            WriteRow(writer, sample, labelCount, featureCount);
            writer.WriteLine();
        }
    }

    internal static string GetHeader(int labelCount, int featureCount)
    {
        var labelHeaders = WellKnownCsvHeaders.TrainingHeader(labelCount);
        return string.Join(",", Enumerable.Range(0, featureCount).Select(index => $"f{index}")) + "," + labelHeaders;
    }

    internal static void WriteRow(TextWriter writer, TrainingDataRow row, int labelCount, int featureCount)
    {
        if (row.Position.Features.Length != featureCount || row.Label.Length != 5)
        {
            throw new InvalidDataException("Training rows must contain the expected features and five canonical outcome labels.");
        }

        foreach (var feature in row.Position.Features)
        {
            writer.Write(FormatFloat(feature));
            writer.Write(',');
        }

        writer.Write(FormatFloat(row.Label[0]));
        writer.Write(',');
        writer.Write(FormatFloat(row.Label[1]));
        if (labelCount == 5)
        {
            writer.Write(',');
            writer.Write(FormatFloat(row.Label[2]));
        }

        writer.Write(',');
        writer.Write(FormatFloat(row.Label[3]));
        if (labelCount == 5)
        {
            writer.Write(',');
            writer.Write(FormatFloat(row.Label[4]));
        }
    }

    private static string FormatFloat(float value)
    {
        return value.ToString("G6", CultureInfo.InvariantCulture);
    }
}
