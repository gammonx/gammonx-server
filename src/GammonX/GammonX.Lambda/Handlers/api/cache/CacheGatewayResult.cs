using System.Text.Json;

using Amazon.Lambda.APIGatewayEvents;

using GammonX.Models.Contracts;

namespace GammonX.Lambda.Handlers;

internal sealed class CacheGatewayResult(
    object result, 
    CacheOperationOutcome outcome) 
    : BaseResponseContract
{
    internal APIGatewayProxyResponse ToResponse()
    {
        return new()
        {
            StatusCode = outcome switch
            {
                CacheOperationOutcome.Unauthorized => 401,
                CacheOperationOutcome.Invalid => 400,
                CacheOperationOutcome.Missing => 404,
                CacheOperationOutcome.Expired => 410,
                CacheOperationOutcome.Conflict => 409,
                _ => 200
            },
            Body = JsonSerializer.Serialize(result, JsonSerializerOptions.Web),
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" }
        };
    }
}
