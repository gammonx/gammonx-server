using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.DynamoDb.Repository;

using GammonX.Models.Contracts;

using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

/// <inheritdoc />
internal sealed class LobbyHandler([FromKeyedServices(typeof(LobbyCommands))] ICacheRepository repository) : IApiLambdaHandler
{
    /// <inheritdoc />
    public async Task<BaseResponseContract?> HandleAsync(APIGatewayProxyRequest request, ILambdaContext context)
    {
        var operation = request.Path.TrimEnd('/').Split('/')[^1];
        
        Guid? actor = null;
        
        if (operation is LobbyCommands.Join 
            or LobbyCommands.Resume 
            or LobbyCommands.Status 
            or LobbyCommands.Cancel)
        {
            if (!Guid.TryParse(Header(request, "X-GammonX-Player"), out var player) || player == Guid.Empty)
            {
                return new CacheGatewayResult(new DistLobbyResult(CacheOperationOutcome.Unauthorized), CacheOperationOutcome.Unauthorized);
            }
            actor = player;
        }
        
        var command = CacheRequest.Read<DistLobbyCommand>(request);
        if (command == null)
        {
            return new CacheGatewayResult(new DistLobbyResult(CacheOperationOutcome.Invalid), CacheOperationOutcome.Invalid);
        }

        using var deadline = CacheRequest.CreateDeadline(context);
        var result = await repository.ExecuteAsync<DistLobbyCommand, DistLobbyResult>(operation, actor, command, deadline.Token);
        return new CacheGatewayResult(result, result.Outcome);
    }

    private static string? Header(APIGatewayProxyRequest request, string name)
    {
        return request.Headers?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }
}
