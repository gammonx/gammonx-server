using System.Net;

using GammonX.Models.Contracts;

namespace GammonX.Server.Services;

/// <inheritdoc />
internal sealed class LobbyClient(IHttpClientFactory clients) : IDistCacheClient
{
    private readonly CacheHttpClient _http = new(clients);

    /// <inheritdoc />
    public async Task<TResult> SendAsync<TCommand, TResult>(
        string operation, 
        TCommand command, 
        Guid? actor, 
        CancellationToken token) 
        where TResult : DistResultBase
    {
        return await _http.SendAsync<TCommand, TResult>(
            $"lobby/{operation}", 
            command, 
            actor,
            (status, result) => (status, result.Outcome) is
                (HttpStatusCode.OK, CacheOperationOutcome.Ok or CacheOperationOutcome.Matched) or
                (HttpStatusCode.Conflict, CacheOperationOutcome.Conflict) or (HttpStatusCode.NotFound, CacheOperationOutcome.Missing) or
                (HttpStatusCode.Gone, CacheOperationOutcome.Expired), 
            token);
    }

}
