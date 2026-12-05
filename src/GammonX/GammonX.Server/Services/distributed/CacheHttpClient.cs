using System.Net;
using System.Text.Json;

using GammonX.Server.Http;

namespace GammonX.Server.Services;

/// <summary>
/// Sends commands to the distributed cache API and retries ambiguous failures.
/// </summary>
/// <remarks>
/// Every cache request can be repeated safely: mutations carry a request id that Lambda deduplicates, and reads have no effect.
/// The per-attempt timeout is configured on the named <see cref="HttpClient"/>.
/// </remarks>
internal sealed class CacheHttpClient(IHttpClientFactory clients, ResilientExecutor retries)
{
    internal async Task<TResult> SendAsync<TCommand, TResult>(
        string path,
        TCommand command,
        Guid? actor,
        Func<HttpStatusCode, TResult, bool> accepts,
        CancellationToken token)
        where TResult : class
    {
        using var client = clients.CreateClient(nameof(LobbyClient));

        return await retries.ExecuteWithRetryAsync(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(command)
            };

            if (actor.HasValue)
            {
                request.Headers.Add("X-GammonX-Player", actor.Value.ToString("D"));
            }

            using var response = await client.SendAsync(request, token);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict or HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                var result = await response.Content.ReadFromJsonAsync<TResult>(token);

                if (result != null && accepts(response.StatusCode, result))
                {
                    return result;
                }

                throw new InvalidDataException("Unexpected cache response.");
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                throw new ArgumentException("Invalid cache request.");
            }

            response.EnsureSuccessStatusCode();
            throw new InvalidDataException("Unexpected cache HTTP status.");
        }, token);
    }

    /// <summary>
    /// Returns whether a failed cache request may have been lost in transit and can be repeated.
    /// </summary>
    /// <param name="ex">The failure of the request.</param>
    /// <returns><c>true</c> for timeouts, transport and payload errors, throttling, and server errors; otherwise <c>false</c>.</returns>
    internal static bool Ambiguous(Exception ex)
    {
        return ex is IOException or JsonException or OperationCanceledException ||
            ex is HttpRequestException {
                StatusCode: null or >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            };
    }
}
