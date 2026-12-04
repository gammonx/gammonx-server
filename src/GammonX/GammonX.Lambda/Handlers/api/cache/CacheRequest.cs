using System.Text;
using System.Text.Json;

using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;

namespace GammonX.Lambda.Handlers;

/// <summary>
/// Reads cache API request bodies and bounds their processing time.
/// </summary>
internal static class CacheRequest
{
    // Leaves time to serialize and return the response before Lambda ends the invocation.
    private static readonly TimeSpan ResponseMargin = TimeSpan.FromSeconds(1);

    // Applies when the context reports no remaining time, as test contexts do.
    private static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Deserializes the request body.
    /// </summary>
    /// <typeparam name="T">The command type.</typeparam>
    /// <param name="request">The API Gateway request.</param>
    /// <returns>The command, or <see langword="null"/> if the body is missing or malformed.</returns>
    internal static T? Read<T>(APIGatewayProxyRequest request) where T : class
    {
        try
        {
            var body = request.IsBase64Encoded ? Encoding.UTF8.GetString(Convert.FromBase64String(request.Body)) : request.Body;
            return JsonSerializer.Deserialize<T>(body ?? "", JsonSerializerOptions.Web);
        }
        catch (Exception)
        {
            // Parsing does no I/O, so any failure is a bad request. A 400 stops the client from retrying it.
            return null;
        }
    }

    /// <summary>
    /// Creates the cancellation source that bounds the repository call.
    /// </summary>
    /// <param name="context">The Lambda context reporting the remaining invocation time.</param>
    /// <returns>A source that cancels <see cref="ResponseMargin"/> before the invocation ends.</returns>
    internal static CancellationTokenSource CreateDeadline(ILambdaContext context)
    {
        var remaining = context.RemainingTime;
        if (remaining <= TimeSpan.Zero)
        {
            return new CancellationTokenSource(DefaultBudget);
        }

        // A canceled call still returns a retryable 503 instead of being cut off without a response.
        var budget = remaining - ResponseMargin;
        return new CancellationTokenSource(budget > TimeSpan.Zero ? budget : TimeSpan.Zero);
    }
}
