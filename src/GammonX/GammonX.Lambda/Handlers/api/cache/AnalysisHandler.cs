using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.DynamoDb.Repository;

using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

/// <summary>
/// POST /analysis/{operation} > Lambda: AnalysisHandler
/// </summary>
/// <remarks>
/// Reads and writes cached match analyses for the DISTRIBUTED game service; see <see cref="AnalysisCommands" />.
/// </remarks>
internal sealed class AnalysisHandler([FromKeyedServices(typeof(AnalysisCommands))] ICacheRepository repository) : IApiLambdaHandler
{
    /// <inheritdoc />
    public async Task<BaseResponseContract?> HandleAsync(APIGatewayProxyRequest request, ILambdaContext context)
    {
        var command = CacheRequest.Read<DistAnalysisCommand>(request);
        using var deadline = CacheRequest.CreateDeadline(context);
        var operation = request.Path.TrimEnd('/').Split('/')[^1];
        var result = command == null ?
            new DistAnalysisResult(CacheOperationOutcome.Invalid) :
            await repository.ExecuteAsync<DistAnalysisCommand, DistAnalysisResult>(operation, null, command, deadline.Token);

        return new CacheGatewayResult(result, result.Outcome);
    }
}
