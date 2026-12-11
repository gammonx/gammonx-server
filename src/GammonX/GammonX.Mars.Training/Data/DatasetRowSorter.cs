using System.Text;

namespace GammonX.Mars.Training.Data;

internal sealed class DatasetRowSorter
{
    internal const long DefaultBufferBytes = 32L * 1024 * 1024;
    internal const int DefaultFanIn = 16;
    private const double TrainingThreshold = 0.85 * (ulong.MaxValue + 1d);

    private static readonly IComparer<Row> ShuffleOrder = Comparer<Row>.Create(CompareRows);
    private static readonly IComparer<Row> InputOrder = Comparer<Row>.Create((left, right) => left.Ordinal.CompareTo(right.Ordinal));

    private readonly string _directory;
    private readonly int _seed;
    private readonly long _bufferBytes;
    private readonly int _fanIn;
    private readonly DiskSorter<Row> _sorter;
    private Guid? _lastGameId;
    private ulong _lastScore;

    internal long TrainingCount { get; private set; }
    internal long ValidationCount { get; private set; }
    internal long RowCount => TrainingCount + ValidationCount;
    internal bool HasBothPartitions => TrainingCount > 0 && ValidationCount > 0;

    internal DatasetRowSorter(string directory, int seed, long bufferBytes, int fanIn)
    {
        _directory = directory;
        _seed = seed;
        _bufferBytes = bufferBytes;
        _fanIn = fanIn;
        _sorter = CreateSorter("rows", ShuffleOrder);
    }

    internal void Add(Guid gameId, string training, string trajectory)
    {
        if (_lastGameId != gameId)
        {
            _lastGameId = gameId;
            _lastScore = GameGroupedShuffler.GetStableScore(gameId, _seed);
        }

        var row = new Row(_lastScore, gameId, RowCount, training, trajectory);
        _sorter.Add(row, row.RetainedBytes);
        if (IsTraining(row.Score))
        {
            TrainingCount++;
        }
        else
        {
            ValidationCount++;
        }
    }

    internal void Write(DatasetPaths output, string trainingHeader, bool allToTraining = false, Encoding? encoding = null)
    {
        var rows = _sorter.ReadSorted();
        if (allToTraining)
        {
            var byOrdinal = CreateSorter("input-order", InputOrder);
            foreach (var row in rows)
            {
                byOrdinal.Add(row, row.RetainedBytes);
            }

            rows = byOrdinal.ReadSorted();
        }

        using var train = new StreamWriter(output.Training, false, encoding ?? new UTF8Encoding(false));
        using var validation = new StreamWriter(output.Validation, false, encoding ?? new UTF8Encoding(false));
        using var trainTrajectory = new StreamWriter(output.TrainingTrajectory, false, Encoding.UTF8);
        using var valTrajectory = new StreamWriter(output.ValidationTrajectory, false, Encoding.UTF8);
        train.WriteLine(trainingHeader);
        validation.WriteLine(trainingHeader);
        trainTrajectory.WriteLine(WellKnownCsvHeaders.TrajectorySidecarHeader);
        valTrajectory.WriteLine(WellKnownCsvHeaders.TrajectorySidecarHeader);

        foreach (var row in rows)
        {
            var isTraining = allToTraining || IsTraining(row.Score);
            var dataWriter = isTraining ? train : validation;
            var trajectoryWriter = isTraining ? trainTrajectory : valTrajectory;
            dataWriter.WriteLine(row.Training);
            trajectoryWriter.WriteLine(row.Trajectory);
        }
    }

    private static bool IsTraining(ulong score)
    {
        return score < TrainingThreshold;
    }

    private static int CompareRows(Row left, Row right)
    {
        var scoreOrder = left.Score.CompareTo(right.Score);
        if (scoreOrder != 0)
        {
            return scoreOrder;
        }

        var gameOrder = left.GameId.CompareTo(right.GameId);
        return gameOrder != 0 ? gameOrder : left.Ordinal.CompareTo(right.Ordinal);
    }

    private static void WriteRow(BinaryWriter writer, Row row)
    {
        Span<byte> gameId = stackalloc byte[16];
        row.GameId.TryWriteBytes(gameId);
        writer.Write(row.Score);
        writer.Write(gameId);
        writer.Write(row.Ordinal);
        writer.Write(row.Training);
        writer.Write(row.Trajectory);
    }

    private static Row ReadRow(BinaryReader reader)
    {
        var score = reader.ReadUInt64();
        Span<byte> gameId = stackalloc byte[16];
        reader.BaseStream.ReadExactly(gameId);
        var ordinal = reader.ReadInt64();
        return new Row(score, new Guid(gameId), ordinal, reader.ReadString(), reader.ReadString());
    }

    private DiskSorter<Row> CreateSorter(string subdirectory, IComparer<Row> comparer)
    {
        var directory = Path.Combine(_directory, subdirectory);
        return new DiskSorter<Row>(directory, comparer, WriteRow, ReadRow, _bufferBytes, _fanIn);
    }

    private readonly record struct Row(ulong Score, Guid GameId, long Ordinal, string Training, string Trajectory)
    {
        // Include text and spare list capacity in the approximate managed memory budget.
        internal long RetainedBytes => 128L + 2L * (Training.Length + (long)Trajectory.Length);
    }
}
