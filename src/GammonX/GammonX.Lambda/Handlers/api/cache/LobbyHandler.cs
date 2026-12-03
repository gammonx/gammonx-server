using System.Text;
using System.Text.Json;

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
        
        DistLobbyCommand? command;
        
        try
        {
            var body = request.IsBase64Encoded ? Encoding.UTF8.GetString(Convert.FromBase64String(request.Body)) : request.Body;
            command = JsonSerializer.Deserialize<DistLobbyCommand>(body ?? "", JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentNullException)
        {
            return new CacheGatewayResult(new DistLobbyResult(CacheOperationOutcome.Invalid), CacheOperationOutcome.Invalid);
        }

        if (command == null)
        {
            return new CacheGatewayResult(new DistLobbyResult(CacheOperationOutcome.Invalid), CacheOperationOutcome.Invalid);
        }

        using var deadline = new CancellationTokenSource(context.RemainingTime > TimeSpan.Zero ? context.RemainingTime : TimeSpan.FromSeconds(30));
        
        var result = await repository.ExecuteAsync<DistLobbyCommand, DistLobbyResult>(operation, actor, command, deadline.Token);
        return new CacheGatewayResult(result, result.Outcome);
    }

    private static string? Header(APIGatewayProxyRequest request, string name)
    {
        return request.Headers?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }
}
