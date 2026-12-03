using System.Net;
using System.Text.Json;

namespace GammonX.Server.Services;

internal sealed class CacheHttpClient(IHttpClientFactory clients)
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
        
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(command)
            };
            
            if (actor.HasValue)
            {
                request.Headers.Add("X-GammonX-Player", actor.Value.ToString("D"));
            }
            
            try
            {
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
            }
            catch (Exception ex) when (attempt < 2 && !token.IsCancellationRequested && Ambiguous(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25 * (attempt + 1)), token);
            }
        }
    }

    internal static bool Ambiguous(Exception ex)
    {
        return ex is IOException or JsonException or OperationCanceledException ||
            ex is HttpRequestException { 
                StatusCode: null or >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests 
            };
    }
}
