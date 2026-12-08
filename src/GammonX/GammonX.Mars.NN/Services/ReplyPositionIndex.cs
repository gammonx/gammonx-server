using System.Runtime.InteropServices;

using GammonX.Engine.Models;

namespace GammonX.Mars.NN.Services
{
    /// <summary>
    /// Assigns an id to every distinct reply position of one root candidate, so that each position is evaluated once.
    /// </summary>
    /// <remarks>
    /// The key holds exactly the board state the evaluation reads and that replies change: the fields, the pinned fields,
    /// the bar and the bear-off counts. Everything else the evaluation reads (board geometry, perspective, turn number,
    /// cube value) is the same for all replies of one root candidate. The keys are stored in a reusable arena,
    /// so that steady-state lookups do not allocate.
    /// </remarks>
    internal sealed class ReplyPositionIndex
    {
        // TODO: maybe make use of gnubg based position id coming up with next PR

        private const int NoPosition = -1;
        private const int InitialCapacity = 256;

        private readonly Dictionary<int, int> _lastByHash = new(InitialCapacity);
        private int[] _keys = [];
        private int[] _previousWithSameHash = new int[InitialCapacity];
        private int _width;

        /// <summary>
        /// Gets the number of distinct positions since the last <see cref="Clear"/>.
        /// </summary>
        public int Count { get; private set; }

        /// <summary>
        /// Forgets all positions, keeping the allocated storage for the next root candidate.
        /// </summary>
        public void Clear()
        {
            _lastByHash.Clear();
            Count = 0;
        }

        /// <summary>
        /// Gets the id of the position of <paramref name="board"/>, adding it when it is new.
        /// </summary>
        /// <param name="board">The reply position.</param>
        /// <param name="added">Set to <c>true</c> when the position was not known before.</param>
        /// <returns>The position id; ids are assigned consecutively from 0 in the order positions are added.</returns>
        public int GetOrAdd(IBoardModel board, out bool added)
        {
            var pins = board as IPinModel;
            var width = board.Fields.Length * (pins == null ? 1 : 2) + 4;
            Span<int> key = stackalloc int[width];
            WriteKey(board, pins, key);

            var hash = Hash(key);
            var hashKnown = _lastByHash.TryGetValue(hash, out var last);
            if (hashKnown)
            {
                for (var id = last; id != NoPosition; id = _previousWithSameHash[id])
                {
                    var samePosition = _keys.AsSpan(id * _width, _width).SequenceEqual(key);
                    if (samePosition)
                    {
                        added = false;
                        return id;
                    }
                }
            }

            added = true;
            return Add(key, hash, hashKnown ? last : NoPosition);
        }

        private int Add(ReadOnlySpan<int> key, int hash, int previousWithSameHash)
        {
            if (Count == 0)
            {
                _width = key.Length;
            }
            else if (key.Length != _width)
            {
                throw new InvalidOperationException("All positions of one root candidate must use the same board layout.");
            }

            var id = Count;
            EnsureCapacity(id + 1);
            key.CopyTo(_keys.AsSpan(id * _width, _width));
            _previousWithSameHash[id] = previousWithSameHash;
            _lastByHash[hash] = id;
            Count++;
            return id;
        }

        private void EnsureCapacity(int positions)
        {
            if (_previousWithSameHash.Length < positions)
            {
                Array.Resize(ref _previousWithSameHash, Math.Max(positions, _previousWithSameHash.Length * 2));
            }

            var keyValues = _previousWithSameHash.Length * _width;
            if (_keys.Length < keyValues)
            {
                Array.Resize(ref _keys, keyValues);
            }
        }

        private static void WriteKey(IBoardModel board, IPinModel? pins, Span<int> key)
        {
            var fields = board.Fields;
            fields.CopyTo(key);
            var offset = fields.Length;

            if (pins != null)
            {
                pins.PinnedFields.CopyTo(key[offset..]);
                offset += fields.Length;
            }

            var bar = board as IHomeBarModel;
            key[offset++] = bar?.HomeBarCountWhite ?? 0;
            key[offset++] = bar?.HomeBarCountBlack ?? 0;
            key[offset++] = board.BearOffCountWhite;
            key[offset] = board.BearOffCountBlack;
        }

        private static int Hash(ReadOnlySpan<int> key)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(key));
            return hash.ToHashCode();
        }
    }
}
