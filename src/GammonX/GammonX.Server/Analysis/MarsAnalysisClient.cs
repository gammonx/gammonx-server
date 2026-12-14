using GammonX.Models.Contracts;

using Newtonsoft.Json;

using System.Net;

namespace GammonX.Server.Analysis;

/// <summary>
/// Analyses matches with the analysis endpoints of the Mars server; see <c>docs/match-analysis.md</c>.
/// </summary>
/// <remarks>
/// The named <see cref="HttpClient"/> <see cref="HttpClientName"/> carries its own timeout
/// (<c>BOT_SERVICE__ANALYSIS_TIMEOUT_SECONDS</c>), separate from the bot move timeout. Requests are not repeated: an
/// analysis is expensive, and the caller asks again after <see cref="AnalysisUnavailableException.RetryAfter"/>.
/// </remarks>
public sealed class MarsAnalysisClient : IMatchAnalysisClient
{
    /// <summary>
    /// Gets the name of the <see cref="HttpClient"/> that reaches the Mars server.
    /// </summary>
    public const string HttpClientName = "MarsAnalysis";

    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(5);

    private readonly IHttpClientFactory _clients;

    /// <summary>
    /// Initializes a new instance of the <see cref="MarsAnalysisClient"/> class.
    /// </summary>
    /// <param name="clients">Creates the <see cref="HttpClientName"/> client.</param>
    public MarsAnalysisClient(IHttpClientFactory clients)
    {
        _clients = clients;
    }

    /// <inheritdoc />
    public async Task<string> GetVersionAsync(CancellationToken cancellationToken)
    {
        var payload = await SendAsync<AnalysisVersionPayload>(HttpMethod.Get, "api/analysis/version", null, cancellationToken);
        return payload.Version;
    }

    /// <inheritdoc />
    public Task<GameAnalysisPayload> AnalyzeGameAsync(AnalyzeGameRequestContract request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SendAsync<GameAnalysisPayload>(HttpMethod.Post, "api/analysis/game", request, cancellationToken);
    }

    /// <inheritdoc />
    public Task<MatchAnalysisPayload> AnalyzeMatchAsync(AnalyzeMatchRequestContract request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SendAsync<MatchAnalysisPayload>(HttpMethod.Post, "api/analysis/match", request, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
        where T : ResponsePayload
    {
        using var client = _clients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, path);
        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new AnalysisUnavailableException("The Mars server is not reachable.", DefaultRetryAfter, exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnalysisUnavailableException("The Mars analysis timed out.", DefaultRetryAfter, exception);
        }

        using (response)
        {
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                throw new InvalidDataException(ReadErrorMessage(json));
            }

            if (!response.IsSuccessStatusCode)
            {
                // a busy Mars server answers 503 with the time a slot is expected to become free
                var retryAfter = response.Headers.RetryAfter?.Delta ?? DefaultRetryAfter;
                throw new AnalysisUnavailableException($"The Mars server answered {(int)response.StatusCode}.", retryAfter);
            }

            var contract = JsonConvert.DeserializeObject<ResponseContract<T>>(json);
            return contract?.Payload ?? throw new AnalysisUnavailableException("The Mars server answered without a payload.", DefaultRetryAfter);
        }
    }

    private static string ReadErrorMessage(string json)
    {
        try
        {
            var error = JsonConvert.DeserializeObject<ResponseContract<RequestErrorPayload>>(json);
            return error?.Payload.Message ?? "The Mars server rejected the history.";
        }
        catch (JsonException)
        {
            return "The Mars server rejected the history.";
        }
    }
}
