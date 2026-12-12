using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GammonX.Mars.Training.Data;

internal static class GameGroupedShuffler
{
    internal const int DefaultValidationSplitSeed = 17;

    internal static IReadOnlyList<Guid> SelectGames(
        IReadOnlyList<Guid> gameIds,
        int gameCount,
        Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(gameIds);

        if (gameCount < 0)
            throw new ArgumentOutOfRangeException(nameof(gameCount), gameCount, "The game count cannot be negative.");

        var uniqueGameIds = gameIds.Distinct().ToList();
        if (gameCount > uniqueGameIds.Count)
            throw new ArgumentOutOfRangeException(nameof(gameCount), gameCount, "The game count cannot exceed the number of available games.");

        random ??= Random.Shared;
        Shuffle(uniqueGameIds, random);
        return uniqueGameIds.Take(gameCount).ToArray();
    }

    private static void Shuffle<T>(IList<T> values, Random random)
    {
        // We shuffle the index array in-place (Fisher-Yates)
        for (var index = values.Count - 1; index > 0; index--)
        {
            var swapIndex = random.Next(index + 1);
            (values[index], values[swapIndex]) = (values[swapIndex], values[index]);
        }
    }

    internal static ulong GetStableScore(Guid gameId, int seed)
    {
        var input = Encoding.UTF8.GetBytes($"{seed.ToString(CultureInfo.InvariantCulture)}:{gameId:D}");
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        return BinaryPrimitives.ReadUInt64BigEndian(hash);
    }
}
