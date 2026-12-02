using System.Net;
using System.Text.Json;
using GammonX.Models.Contracts;

namespace GammonX.Server.Services;

/// <summary>Executes domain operations through the authenticated lobby gateway.</summary>
internal interface ILobbyClient
{
    /// <summary>Sends one logical request and reconciles an ambiguous result using its original identity.</summary>
    /// <param name="operation">Matchmaking route beneath /lobby/.</param>
    /// <param name="command">Operation arguments and retry identity.</param>
    /// <param name="actor">Verified player for participant routes, or null for worker operations.</param>
    /// <param name="token">Cancels transport and retries.</param>
    /// <returns>The domain result returned by Lambda.</returns>
    Task<DistLobbyResult> SendAsync(
        string operation,
        DistLobbyCommand command,
        Guid? actor,
        CancellationToken token);
}

internal sealed class LobbyClient(IHttpClientFactory clients) : ILobbyClient
{
    /// <inheritdoc />
    public async Task<DistLobbyResult> SendAsync(string operation, DistLobbyCommand command, Guid? actor, CancellationToken token)
    {
        using var client = clients.CreateClient(nameof(LobbyClient));
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"lobby/{operation}")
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
                    var result = await response.Content.ReadFromJsonAsync<DistLobbyResult>(token);
                    if (result != null && (response.StatusCode, result.Outcome) is
                        (HttpStatusCode.OK, DistLobbyOutcome.Ok or DistLobbyOutcome.Matched) or
                        (HttpStatusCode.Conflict, DistLobbyOutcome.Conflict) or
                        (HttpStatusCode.NotFound, DistLobbyOutcome.Missing) or (HttpStatusCode.Gone, DistLobbyOutcome.Expired))
                    {
                        return result;
                    }
                    throw new InvalidDataException("Unexpected lobby response.");
                }
                if (response.StatusCode == HttpStatusCode.BadRequest)
                {
                    throw new ArgumentException("Invalid lobby request.");
                }
                response.EnsureSuccessStatusCode();
                throw new InvalidDataException("Unexpected lobby HTTP status.");
            }
            catch (Exception ex) when (attempt < 2 && !token.IsCancellationRequested && Ambiguous(ex))
            {
                // Lambda resolves the same request against its committed receipt before any new write.
                await Task.Delay(TimeSpan.FromMilliseconds(25 * (attempt + 1)), token);
            }
        }
    }

    private static bool Ambiguous(Exception ex)
    {
        return ex is IOException or JsonException or OperationCanceledException ||
            ex is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests };
    }
}
