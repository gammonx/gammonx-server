using GammonX.Models.Enums;

using GammonX.Server.Bot;
using GammonX.Server.Repository;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Services;

internal static class RankedBotRatings
{
    private static readonly BotLevel[] BotLevels = { BotLevel.Easy, BotLevel.Medium, BotLevel.Hard, BotLevel.Expert };

    internal static async Task<(BotLevel Level, double Rating)[]> GetBotRatingsAsync(IRepositoryClient client, MatchVariant variant, MatchType type, CancellationToken cancellationToken)
    {
        var responses = await Task.WhenAll(BotLevels.Select(level =>
        {
            var botPlayerId = WellKnownBotPlayers.GetBotPlayerId(level);
            return client.GetRatingAsync(botPlayerId, variant, type, cancellationToken);
        }));

        // Preserve level order for equal-distance ties. Missing metadata from older APIs is not a recorded rating.
        return responses.Select((response, index) => (Response: response, Level: BotLevels[index]))
            .Where(value => value.Response?.HasRecordedRating == true && double.IsFinite(value.Response.Rating))
            .Select(value => (value.Level, value.Response!.Rating))
            .ToArray();
    }

    internal static BotLevel SelectBotLevel(double rating, (BotLevel Level, double Rating)[] bots)
    {
        if (bots.Length > 0)
        {
            return bots.OrderBy(bot => Math.Abs(bot.Rating - rating)).First().Level;
        }
        return rating switch { < 1000 => BotLevel.Easy, < 1200 => BotLevel.Medium, < 1500 => BotLevel.Hard, _ => BotLevel.Expert };
    }
}
