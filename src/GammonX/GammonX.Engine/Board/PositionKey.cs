using System.Runtime.InteropServices;
using GammonX.Engine.Models;

namespace GammonX.Engine.Board
{
    /// <summary>
    /// Writes the state of a board position as a flat key of integers, for equality checks, hashing and position
    /// indices.
    /// </summary>
    /// <remarks>
    /// The key holds the fields, the pinned fields (Plakoto), the bar counts, the bear-off counts and the doubling
    /// cube (Backgammon). The history, the game modus and the board geometry are not part of it; callers compare
    /// the modus separately when boards of different variants can meet.
    /// </remarks>
    internal static class PositionKey
    {
        private const int CubeOwnerNone = 0;
        private const int CubeOwnerWhite = 1;
        private const int CubeOwnerBlack = 2;

        /// <summary>
        /// Gets the key length of a board.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <returns>The number of integers <see cref="Write"/> writes.</returns>
        public static int Length(IBoardModel board)
        {
            var fieldCount = board.Fields.Length;
            var pinCount = board is IPinModel ? fieldCount : 0;
            var cubeCount = board is IDoublingCubeModel ? 2 : 0;
            return fieldCount + pinCount + 4 + cubeCount;
        }

        /// <summary>
        /// Writes the key of a board.
        /// </summary>
        /// <param name="board">The board position.</param>
        /// <param name="key">Receives the key; must hold <see cref="Length"/> integers.</param>
        public static void Write(IBoardModel board, Span<int> key)
        {
            var fields = board.Fields;
            fields.CopyTo(key);
            var offset = fields.Length;

            if (board is IPinModel pins)
            {
                pins.PinnedFields.CopyTo(key[offset..]);
                offset += fields.Length;
            }

            var bar = board as IHomeBarModel;
            key[offset++] = bar?.HomeBarCountWhite ?? 0;
            key[offset++] = bar?.HomeBarCountBlack ?? 0;
            key[offset++] = board.BearOffCountWhite;
            key[offset++] = board.BearOffCountBlack;

            if (board is IDoublingCubeModel cube)
            {
                key[offset++] = cube.DoublingCubeValue;
                key[offset] = cube.DoublingCubeOwner switch
                {
                    null => CubeOwnerNone,
                    true => CubeOwnerWhite,
                    false => CubeOwnerBlack,
                };
            }
        }

        /// <summary>
        /// Hashes a key by its bytes.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The hash code.</returns>
        public static int Hash(ReadOnlySpan<int> key)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(key));
            return hash.ToHashCode();
        }
    }
}
