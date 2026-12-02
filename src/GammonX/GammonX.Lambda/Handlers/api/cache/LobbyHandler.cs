using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

using GammonX.Lambda.Services;
using GammonX.Models.Contracts;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GammonX.Lambda.Handlers;

internal sealed class LobbyHandler(
    IServiceProvider services, 
    IConfiguration configuration) 
    : IApiLambdaHandler
{
    public async Task<BaseResponseContract?> HandleAsync(APIGatewayProxyRequest request, ILambdaContext context)
    {
        var expected = configuration["LIVE_STATE:SERVICE_TOKEN"];
        var authorization = Header(request, "Authorization");
        
        if (string.IsNullOrWhiteSpace(expected) || authorization == null || !CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + expected)), SHA256.HashData(Encoding.UTF8.GetBytes(authorization))))
        {
            return new LobbyGatewayResult(new(DistLobbyOutcome.Unauthorized));
        }
        
        var operation = request.Path.TrimEnd('/').Split('/')[^1];
        
        Guid? actor = null;
        
        if (operation is LobbyCommands.Join 
            or LobbyCommands.Resume 
            or LobbyCommands.Status 
            or LobbyCommands.Cancel)
        {
            if (!Guid.TryParse(Header(request, "X-GammonX-Player"), out var player) || player == Guid.Empty)
            {
                return new LobbyGatewayResult(new(DistLobbyOutcome.Unauthorized));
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
            return new LobbyGatewayResult(new(DistLobbyOutcome.Invalid));
        }

        if (command == null)
        {
            return new LobbyGatewayResult(new(DistLobbyOutcome.Invalid));
        }

        var repo = services.GetRequiredService<LobbyRepository>();
        using var deadline = new CancellationTokenSource(context.RemainingTime > TimeSpan.Zero ? context.RemainingTime : TimeSpan.FromSeconds(30));
        
        return new LobbyGatewayResult(await repo.ExecuteAsync(operation, actor, command, deadline.Token));
    }

    private static string? Header(APIGatewayProxyRequest request, string name)
    {
        return request.Headers?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }
}

internal sealed class LobbyGatewayResult(DistLobbyResult result) : BaseResponseContract
{
    internal APIGatewayProxyResponse ToResponse()
    {
        return new()
        {
            StatusCode = result.Outcome switch
            {
                DistLobbyOutcome.Unauthorized => 401,
                DistLobbyOutcome.Invalid => 400,
                DistLobbyOutcome.Missing => 404,
                DistLobbyOutcome.Expired => 410,
                DistLobbyOutcome.Conflict => 409,
                _ => 200
            },
            Body = JsonSerializer.Serialize(result, JsonSerializerOptions.Web),
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" }
        };
    }
}
