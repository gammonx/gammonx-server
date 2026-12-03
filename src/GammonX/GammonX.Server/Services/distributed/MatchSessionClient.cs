using System.Net;

using GammonX.Models.Contracts;

namespace GammonX.Server.Services;

/// <inheritdoc />
internal sealed class MatchSessionClient(IHttpClientFactory clients) : IDistCacheClient
{
    private readonly CacheHttpClient _http = new(clients);

    /// <inheritdoc />
    public Task<TResult> SendAsync<TCommand, TResult>(
        string operation, 
        TCommand command, 
        Guid? actor, 
        CancellationToken token) 
        where TResult : DistResultBase
    {
        return _http.SendAsync<TCommand, TResult>(
            $"session/{operation}", 
            command, 
            null,
            (status, result) => (status, result.Outcome) is (HttpStatusCode.OK, CacheOperationOutcome.Ok) or
                (HttpStatusCode.Conflict, CacheOperationOutcome.Conflict) or (HttpStatusCode.NotFound, CacheOperationOutcome.Missing), 
            token);
    }
}
