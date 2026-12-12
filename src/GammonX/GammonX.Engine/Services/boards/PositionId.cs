using GammonX.Engine.Models;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Services;

/// <summary>
/// Converts standard backgammon boards to and from GNUbgs unpadded, 14-character Position ID.
/// </summary>
/// <seealso cref="https://www.gnu.org/software/gnubg/manual/html_node/A-technical-description-of-the-Position-ID.html"/>
public static class PositionId
{
    // TODO: create abstraction and then implemnt for tavla, plakoto and fevga
    // TODO: use for board equality and hashing in move generation

    private const int Checkers = 15;

    private const int Points = 24;

    private const int KeyBytes = 10;

    /// <summary>
    /// Encodes the checker placement relative to the player about to roll.
    /// </summary>
    /// <param name="board">Standard backgammon board, including bar and bearoff counts.</param>
    /// <param name="nextIsWhite">Whether white rolls next.</param>
    /// <returns>The canonical Position ID used in GNUbg and WildBG datasets.</returns>
    public static string Encode(IBoardModel board, bool nextIsWhite)
    {
        ArgumentNullException.ThrowIfNull(board);
        if (board.Modus != GameModus.Backgammon || board is not IHomeBarModel bars || board.Fields.Length != Points)
        {
            throw new ArgumentException("Expected a standard backgammon board.", nameof(board));
        }

        var key = new byte[KeyBytes];
        var bit = 0;
        // First encode the player who just moved, then the player on roll.
        WriteSide(!nextIsWhite);
        WriteSide(nextIsWhite);

        return Convert.ToBase64String(key)[..14];

        void WriteSide(bool white)
        {
            int off = white ? board.BearOffCountWhite : board.BearOffCountBlack;
            if (off is < 0 or > Checkers)
            {
                throw new ArgumentException("Invalid bearoff count.", nameof(board));
            }

            int total = off;
            for (int point = 0; point <= Points; point++)
            {
                int count;
                if (point == Points)
                {
                    count = white ? bars.HomeBarCountWhite : bars.HomeBarCountBlack;
                }
                else
                {
                    int field = board.Fields[FieldIndex(white, point)];
                    if (field is < -Checkers or > Checkers)
                    {
                        throw new ArgumentException("Invalid point occupancy.", nameof(board));
                    }
                    count = Math.Max(0, white ? -field : field);
                }

                if (count < 0 || count > Checkers - total)
                {
                    throw new ArgumentException("Invalid checker count.", nameof(board));
                }
                
                total += count;
                for (int checker = 0; checker < count; checker++, bit++)
                {
                    key[bit / 8] |= (byte)(1 << (bit % 8));
                
                }
                bit++; // Zero terminates the unary count, including an empty point.
            }

            if (total != Checkers)
            {
                throw new ArgumentException("Expected fifteen checkers per player including bearoffs.", nameof(board));
            }
        }
    }

    /// <summary>Restores a cubeless checker position, assigning the on-roll player the requested color.</summary>
    /// <param name="positionId">Canonical GNUbg or WildBG Position ID.</param>
    /// <param name="nextIsWhite">Mars color to assign to the player on roll.</param>
    /// <returns>A standard backgammon board with a centered cube at one and empty history.</returns>
    /// <exception cref="FormatException">The ID is malformed or its checker placement is invalid.</exception>
    public static IBoardModel Decode(string positionId, bool nextIsWhite)
    {
        ArgumentNullException.ThrowIfNull(positionId);
        if (positionId.Length != 14)
        {
            throw new FormatException("Expected a 14-character GNUbg Position ID.");
        }

        byte[] key = Convert.FromBase64String(positionId + "==");
        if (key.Length != KeyBytes || Convert.ToBase64String(key)[..14] != positionId)
        {
            throw new FormatException("Noncanonical GNUbg Position ID.");
        }

        var board = new BoardModelContract { Fields = new int[Points], DoublingCubeValue = 1 };
        var bit = 0;
        ReadSide(!nextIsWhite);
        ReadSide(nextIsWhite);
        
        while (bit < KeyBytes * 8)
        {
            if (ReadBit())
            {
                throw new FormatException("Nonzero bits after the last bar.");
            }
        }

        return BoardServiceFactory.Create(GameModus.Backgammon).CreateBoard(board);

        bool ReadBit()
        {
            if (bit >= KeyBytes * 8)
            {
                throw new FormatException("Missing point or bar terminator.");
            }
            int index = bit++;
            return (key[index / 8] & (1 << (index % 8))) != 0;
        }

        void ReadSide(bool white)
        {
            int remaining = Checkers;
            for (int point = 0; point <= Points; point++)
            {
                int count = 0;
                while (ReadBit())
                {
                    if (++count > remaining)
                    {
                        throw new FormatException("More than fifteen checkers on one side.");
                    }
                }
                remaining -= count;
                if (point == Points)
                {
                    if (white)
                    {
                        board.HomeBarCountWhite = count;
                        board.BearOffCountWhite = remaining;
                    }
                    else
                    {
                        board.HomeBarCountBlack = count;
                        board.BearOffCountBlack = remaining;
                    }
                }
                else if (count > 0)
                {
                    int field = FieldIndex(white, point);
                    if (board.Fields[field] != 0)
                    {
                        throw new FormatException("Both players occupy the same point.");
                    }
                    board.Fields[field] = white ? -count : count;
                }
            }
        }
    }

    private static int FieldIndex(bool white, int pointFromAce)
    {
        return white ? Points - 1 - pointFromAce : pointFromAce;
    }
}
