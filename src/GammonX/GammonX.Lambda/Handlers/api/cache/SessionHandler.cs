using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.Models.Contracts;

using GammonX.DynamoDb.Repository;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

/// <inheritdoc />
internal sealed class SessionHandler([FromKeyedServices(typeof(SessionCommands))] ICacheRepository store) : IApiLambdaHandler
{
    /// <inheritdoc />
    public async Task<BaseResponseContract?> HandleAsync(APIGatewayProxyRequest request, ILambdaContext context)
    {
        var command = CacheRequest.Read<DistSessionCommand>(request);
        using var deadline = CacheRequest.CreateDeadline(context);
        var result = command == null ? 
            new DistSessionResult(CacheOperationOutcome.Invalid) :
            await store.ExecuteAsync<DistSessionCommand, DistSessionResult>(request.Path.TrimEnd('/').Split('/')[^1], null, command, deadline.Token);
        
        return new CacheGatewayResult(result, result.Outcome);
    }
}
