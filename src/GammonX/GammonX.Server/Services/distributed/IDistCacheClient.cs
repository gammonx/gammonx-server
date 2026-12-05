using GammonX.Models.Contracts;

/// <summary>
/// Executes domain operations through the cache gateway.
/// </summary>
internal interface IDistCacheClient
{
    /// <summary>Sends one logical request and reconciles an ambiguous result using its original identity.</summary>
    /// <param name="operation">Cache operation.</param>
    /// <param name="command">Operation arguments and retry identity.</param>
    /// <param name="actor">Verified player for participant routes, or null for worker operations.</param>
    /// <param name="token">Cancels transport and retries.</param>
    /// <returns>The domain result returned by Lambda.</returns>
    Task<TResult> SendAsync<TCommand, TResult>(
        string operation,
        TCommand command,
        Guid? actor,
        CancellationToken token)
        where TResult : DistResultBase;
}