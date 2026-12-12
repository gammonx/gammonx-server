using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Lambda.Extensions;

using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

using System.Globalization;

namespace GammonX.Lambda.Handlers;

/// <summary>
/// GET /players/{id}/matches?limit=&amp;cursor= > Lambda: GetPlayerMatchesHandler
/// </summary>
/// <remarks>
/// Reads all match items of the player through <c>GSI1</c> (sort key prefix <c>MATCH#</c>), orders them by
/// <c>EndedAt</c>, newest first, and returns one page. The cursor is opaque and names the last match of the previous
/// page. Every page reads all match items of the player, because <c>GSI1SK</c> holds no timestamp.
/// </remarks>
public class GetPlayerMatchesHandler : LambdaHandlerBaseImpl, IApiLambdaHandler
{
    /// <summary>
    /// Gets the page size when the request has no <c>limit</c>.
    /// </summary>
    public const int DefaultLimit = 20;

    /// <summary>
    /// Gets the largest page size a request may ask for.
    /// </summary>
    public const int MaxLimit = 100;

    // 16 hex digits of the end time ticks followed by the 32 hex digits of the match id
    private const int CursorLength = 48;

    /// <summary>
    /// Initializes a new instance of the <see cref="GetPlayerMatchesHandler"/> class.
    /// </summary>
    /// <param name="repo">The storage repository.</param>
    public GetPlayerMatchesHandler(IDynamoDbRepository repo) : base(repo)
    {
        // pass
    }

    // <inheritdoc />
    public async Task<BaseResponseContract?> HandleAsync(APIGatewayProxyRequest request, ILambdaContext context)
    {
        try
        {
            if (Repo == null)
            {
                context.Logger.LogInformation("Setting up DI services...");
                var services = Startup.Configure();
                Repo = services.GetRequiredService<IDynamoDbRepository>();
            }

            var playerId = Guid.Parse(request.PathParameters["id"]);
            var limit = ReadLimit(request);
            var cursor = ReadCursor(request);

            var matches = await Repo.GetItemsByGSIPKAsync<MatchItem>(playerId);
            var ordered = matches
                .Select(match => (Match: match, Key: CreateCursor(match)))
                .OrderByDescending(entry => entry.Key, StringComparer.Ordinal)
                .ToList();

            // the cursor sorts like the order, so the next page starts behind it
            var remaining = cursor == null
                ? ordered
                : ordered.Where(entry => string.CompareOrdinal(entry.Key, cursor) < 0).ToList();
            var page = remaining.Take(limit).ToList();
            var hasMore = remaining.Count > page.Count;

            return new PlayerMatchesResponseContract
            {
                Matches = page.Select(entry => entry.Match.ToMatchSummary()).ToList(),
                NextCursor = hasMore ? page[^1].Key : null,
            };
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, $"An error occurred while reading player matches. Error '{ex.Message}'.");
            throw;
        }
    }

    private static string CreateCursor(MatchItem match)
    {
        // fixed-width hex digits compare in the same order as the end time and the id
        return match.EndedAt.Ticks.ToString("x16", CultureInfo.InvariantCulture) + match.Id.ToString("N");
    }

    private static int ReadLimit(APIGatewayProxyRequest request)
    {
        if (request.QueryStringParameters?.TryGetValue("limit", out var value) != true)
        {
            return DefaultLimit;
        }

        var limit = int.Parse(value!, NumberStyles.None, CultureInfo.InvariantCulture);
        if (limit is < 1 or > MaxLimit)
        {
            throw new FormatException($"The limit must be between 1 and {MaxLimit}.");
        }

        return limit;
    }

    private static string? ReadCursor(APIGatewayProxyRequest request)
    {
        if (request.QueryStringParameters?.TryGetValue("cursor", out var value) != true || string.IsNullOrEmpty(value))
        {
            return null;
        }

        var isCursor = value.Length == CursorLength && value.All(Uri.IsHexDigit);
        if (!isCursor)
        {
            throw new FormatException("The cursor is not valid.");
        }

        return value.ToLowerInvariant();
    }
}
