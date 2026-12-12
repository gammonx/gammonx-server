using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.DynamoDb.Items;
using GammonX.DynamoDb.Repository;

using GammonX.Models.Contracts;
using GammonX.Models.History.MAT;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

/// <summary>
/// GET /matches/{id}/history > Lambda: GetMatchHistoryHandler
/// </summary>
/// <remarks>
/// Returns the stored match history in its binary encoding (GZip-compressed MAT text) as base64, ready for the Mars
/// match analysis. A match without a stored history returns <c>Found = false</c>.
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
            var history = await Repo.ReadAsync<MatchHistoryItem>(matchId, HistorySortKey);
            if (history == null)
            {
                return new MatchHistoryResponseContract { MatchId = matchId, Found = false };
            }

            // the item model holds the decoded text; the response carries the compact stored encoding again
            var compressed = new MATParser().EncodeBinary(history.Data);
            return new MatchHistoryResponseContract
            {
                MatchId = matchId,
                Found = true,
                Format = history.Format,
                Data = Convert.ToBase64String(compressed),
            };
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, $"An error occurred while reading match history. Error '{ex.Message}'.");
            throw;
        }
    }
}
