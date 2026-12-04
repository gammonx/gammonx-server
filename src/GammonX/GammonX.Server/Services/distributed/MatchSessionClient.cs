using System.Net;

using GammonX.Models.Contracts;

namespace GammonX.Server.Services;

/// <inheritdoc />
internal sealed class MatchSessionClient(CacheHttpClient http) : IDistCacheClient
{
    /// <inheritdoc />
    public Task<TResult> SendAsync<TCommand, TResult>(
        string operation, 
        TCommand command, 
        Guid? actor, 
        CancellationToken token) 
        where TResult : DistResultBase
    {
        return http.SendAsync<TCommand, TResult>(
            $"session/{operation}", 
            command, 
            null,
            (status, result) => (status, result.Outcome) is (HttpStatusCode.OK, CacheOperationOutcome.Ok) or
                (HttpStatusCode.Conflict, CacheOperationOutcome.Conflict) or (HttpStatusCode.NotFound, CacheOperationOutcome.Missing), 
            token);
    }
}
