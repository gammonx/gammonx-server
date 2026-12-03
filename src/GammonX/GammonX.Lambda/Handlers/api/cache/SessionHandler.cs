using System.Text;
using System.Text.Json;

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
        DistSessionCommand? command;
        
        try
        {
            var body = request.IsBase64Encoded ? Encoding.UTF8.GetString(Convert.FromBase64String(request.Body)) : request.Body;
            command = JsonSerializer.Deserialize<DistSessionCommand>(body ?? "", JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentNullException)
        {
            command = null;
        }
        
        using var deadline = new CancellationTokenSource(context.RemainingTime > TimeSpan.Zero ? context.RemainingTime : TimeSpan.FromSeconds(30));
        var result = command == null ? 
            new DistSessionResult(CacheOperationOutcome.Invalid) :
            await store.ExecuteAsync<DistSessionCommand, DistSessionResult>(request.Path.TrimEnd('/').Split('/')[^1], null, command, deadline.Token);
        
        return new CacheGatewayResult(result, result.Outcome);
    }
}
