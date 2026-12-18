using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

/// <summary>
/// GET /matches/{id}/history > Lambda: GetMatchHistoryHandler
/// </summary>
/// <remarks>
/// Returns the stored match history in its binary encoding (GZip-compressed MAT text) as base64, ready for the Mars
/// match analysis, together with the match context the analysis needs: variant, modus and type from the match items,
/// the players, and their rating change of a ranked match. A match without a stored history returns
/// <c>Found = false</c> with its context. Only the game service calls this route.
/// </remarks>
public class GetMatchHistoryHandler : LambdaHandlerBaseImpl, IApiLambdaHandler
{
    private const string HistorySortKey = "HISTORY";

    /// <summary>
    /// Initializes a new instance of the <see cref="GetMatchHistoryHandler"/> class.
    /// </summary>
    /// <param name="repo">The storage repository.</param>
    public GetMatchHistoryHandler(IDynamoDbRepository repo) : base(repo)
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

            var matchId = Guid.Parse(request.PathParameters["id"]);
            var response = new MatchHistoryResponseContract { MatchId = matchId };

            // the context is returned without a history too, so the game service can check the players first
            await AddMatchContextAsync(response);

            var history = await Repo.ReadAsync<MatchHistoryItem>(matchId, HistorySortKey);
            if (history == null)
            {
                return response;
            }

            // the item model holds the decoded text; the response carries the compact stored encoding again
            var compressed = new MATParser().EncodeBinary(history.Data);
            response.Found = true;
            response.Format = history.Format;
            response.Data = Convert.ToBase64String(compressed);
            return response;
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, $"An error occurred while reading match history. Error '{ex.Message}'.");
            throw;
        }
    }

    private async Task AddMatchContextAsync(MatchHistoryResponseContract response)
    {
        // every player of the match has their own match item
        var matchItems = (await Repo!.GetItemsAsync<MatchItem>(response.MatchId)).ToList();
        var firstItem = matchItems.FirstOrDefault();
        if (firstItem == null)
        {
            return;
        }

        response.Variant = firstItem.Variant;
        response.Modus = firstItem.Modus;
        response.Type = firstItem.Type;
        foreach (var matchItem in matchItems)
        {
            var ratingChange = await ReadRatingChangeAsync(matchItem);
            var participant = new MatchParticipantContract { PlayerId = matchItem.PlayerId, RatingChange = ratingChange };
            response.Players.Add(participant);
        }
    }

    private async Task<double?> ReadRatingChangeAsync(MatchItem matchItem)
    {
        if (matchItem.Modus != MatchModus.Ranked)
        {
            return null;
        }

        var key = new RatingPeriodItem
        {
            PlayerId = matchItem.PlayerId,
            MatchId = matchItem.Id,
            Variant = matchItem.Variant,
            Type = matchItem.Type,
            Modus = matchItem.Modus,
        };
        // the rating is calculated after the match was stored, so the period can still be missing
        var period = await Repo!.ReadAsync<RatingPeriodItem>(matchItem.PlayerId, key.SK);
        return period?.PostMatchRating - period?.PlayerRating;
    }
}
