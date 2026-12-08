using GammonX.Engine.Models;

namespace GammonX.Engine.Board
{
    /// <summary>
    /// Assigns an id to every distinct board position, optionally qualified by a tag, so that each position is
    /// handled once.
    /// </summary>
    /// <remarks>
    /// The key is the <see cref="PositionKey"/> of the board plus the tag. Keys are stored in a reusable arena and
    /// looked up by hash, so that steady-state lookups do not allocate. All positions between two calls of
    /// <see cref="Clear"/> must have the same key length, which holds for boards of one variant.
    /// </remarks>
    internal sealed class PositionIndex
    {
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
        /// Forgets all positions, keeping the allocated storage for the next use.
        /// </summary>
        public void Clear()
        {
            _lastByHash.Clear();
            Count = 0;
        }

        /// <summary>
        /// Gets the id of the position of <paramref name="board"/>, adding it when it is new.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <param name="added">Set to <c>true</c> when the position was not known before.</param>
        /// <returns>The position id; ids are assigned consecutively from 0 in the order positions are added.</returns>
        public int GetOrAdd(IBoardModel board, out bool added)
        {
            return GetOrAdd(board, 0, out added);
        }

        /// <summary>
        /// Gets the id of the position of <paramref name="board"/> with a tag, adding it when it is new.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <param name="tag">Distinguishes equal positions in different contexts, for example the remaining dice.</param>
        /// <param name="added">Set to <c>true</c> when the position and tag were not known before.</param>
        /// <returns>The position id; ids are assigned consecutively from 0 in the order positions are added.</returns>
        public int GetOrAdd(IBoardModel board, int tag, out bool added)
        {
            var positionLength = PositionKey.Length(board);
            Span<int> key = stackalloc int[positionLength + 1];
            PositionKey.Write(board, key);
            key[positionLength] = tag;

            var hash = PositionKey.Hash(key);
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
                throw new InvalidOperationException("All positions between two clears must use the same board layout.");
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
    }
}
