using System.Text;

namespace GammonX.Mars.Training.Data;

internal sealed class DiskSorter<T>(
    string directory,
    IComparer<T> comparer,
    Action<BinaryWriter, T> write,
    Func<BinaryReader, T> read,
    long bufferBytes,
    int fanIn)
{
    private readonly List<T> _buffer = [];
    private readonly long _bufferBytes = bufferBytes > 0 ? bufferBytes : throw new ArgumentOutOfRangeException(nameof(bufferBytes));
    private readonly int _fanIn = fanIn > 1 ? fanIn : throw new ArgumentOutOfRangeException(nameof(fanIn));
    private long _bufferedBytes;
    private long _runCount;

    internal void Add(T record, long retainedBytes)
    {
        if (_buffer.Count > 0 && retainedBytes > _bufferBytes - _bufferedBytes)
        {
            SpillBuffer();
        }

        _buffer.Add(record);
        _bufferedBytes += retainedBytes;
    }

    internal IEnumerable<T> ReadSorted()
    {
        if (_runCount == 0)
        {
            _buffer.Sort(comparer);
            return _buffer;
        }

        SpillBuffer();
        _buffer.TrimExcess();

        // Number the runs so a pass needs only the paths for its current group.
        var pass = 0;
        var inputCount = _runCount;
        while (inputCount > _fanIn)
        {
            var outputCount = 0L;
            for (var start = 0L; start < inputCount;)
            {
                var count = (int)Math.Min(_fanIn, inputCount - start);
                var mergedPath = RunPath(pass + 1, outputCount++);
                var records = MergeRuns(pass, start, count);
                WriteRun(mergedPath, records);

                for (var index = 0; index < count; index++)
                {
                    File.Delete(RunPath(pass, start + index));
                }

                start += count;
            }

            inputCount = outputCount;
            pass++;
        }

        return MergeRuns(pass, 0, (int)inputCount);
    }

    private void SpillBuffer()
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(directory);
        _buffer.Sort(comparer);
        WriteRun(RunPath(0, _runCount++), _buffer);
        _buffer.Clear();
        _bufferedBytes = 0;
    }

    private string RunPath(int pass, long index)
    {
        return Path.Combine(directory, FormattableString.Invariant($"{pass}-{index}.run"));
    }

    private void WriteRun(string path, IEnumerable<T> records)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan);
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        foreach (var record in records)
        {
            write(writer, record);
        }
    }

    private IEnumerable<T> MergeRuns(int pass, long start, int count)
    {
        var readers = new BinaryReader?[count];
        var endPositions = new long[count];
        var nextRecords = new PriorityQueue<int, T>(count, comparer);

        try
        {
            for (var index = 0; index < count; index++)
            {
                var path = RunPath(pass, start + index);
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                var reader = new BinaryReader(stream, Encoding.UTF8);
                readers[index] = reader;
                endPositions[index] = stream.Length;
                if (endPositions[index] > 0)
                {
                    nextRecords.Enqueue(index, read(reader));
                }
            }

            while (nextRecords.TryDequeue(out var index, out var record))
            {
                yield return record;
                var reader = readers[index]!;
                if (reader.BaseStream.Position < endPositions[index])
                {
                    nextRecords.Enqueue(index, read(reader));
                }
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader?.Dispose();
            }
        }
    }
}
