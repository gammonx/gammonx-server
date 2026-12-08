using GammonX.Models.Enums;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private const int ParityMaxPlies = 200;
    private const int ParityMismatchesShown = 5;

    private static readonly GameModus[] ParityModi =
        [GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Fevga, GameModus.Plakoto];

    /// <summary>
    /// Writes the parity lines to a reference file, or compares them line by line with an existing reference.
    /// </summary>
    /// <remarks>
    /// Both sides are streamed, so the reference may be larger than the available memory.
    /// </remarks>
    /// <param name="name">The output prefix of the check, for example <c>FEATURE_PARITY</c>.</param>
    /// <param name="path">The reference file.</param>
    /// <param name="write"><c>true</c> to write the reference, <c>false</c> to compare against it.</param>
    /// <param name="lines">The parity lines of the current build.</param>
    /// <exception cref="InvalidDataException">The check found a different line.</exception>
    private void WriteOrCheckParity(string name, string path, bool write, IEnumerable<string> lines)
    {
        if (write)
        {
            var written = 0;
            using (var writer = new StreamWriter(path))
            {
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                    written++;
                }
            }

            output.WriteLine($"{name},written,{written},{Path.GetFullPath(path)}");
            return;
        }

        using var reader = new StreamReader(path);
        using var actualLines = lines.GetEnumerator();
        var checkedLines = 0;
        var mismatches = 0;
        while (true)
        {
            var expected = reader.ReadLine();
            var hasActual = actualLines.MoveNext();
            var bothEnded = expected == null && !hasActual;
            if (bothEnded)
            {
                break;
            }

            var actual = hasActual ? actualLines.Current : "<missing>";
            expected ??= "<missing>";
            if (expected != actual)
            {
                mismatches++;
                if (mismatches <= ParityMismatchesShown)
                {
                    output.WriteLine($"{name}_MISMATCH,{checkedLines}");
                    output.WriteLine($"  expected {expected}");
                    output.WriteLine($"  actual   {actual}");
                }
            }

            checkedLines++;
        }

        output.WriteLine($"{name},checked,{checkedLines},mismatches={mismatches}");
        if (mismatches > 0)
        {
            throw new InvalidDataException($"{mismatches} {name} lines differ from the reference.");
        }
    }
}
