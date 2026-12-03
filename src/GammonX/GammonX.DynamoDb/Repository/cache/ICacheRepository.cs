using GammonX.Models.Contracts;

namespace GammonX.DynamoDb.Repository;

/// <summary>
/// Represents a repository for caching operations in the GammonX application.
/// </summary>
public interface ICacheRepository
{
    /// <summary>
    /// Executes a cache operation with the given command and returns the result.
    /// </summary>
    /// <typeparam name="TCommand">The type of the command.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="operation">The operation to execute.</param>
    /// <param name="actor">The actor performing the operation, if applicable.</param>
    /// <param name="request">The command to execute.</param>
    /// <param name="token">The cancellation token.</param>
    /// <returns>The result of the operation.</returns>
    public Task<TResult> ExecuteAsync<TCommand, TResult>(
        string operation, 
        Guid? actor, 
        TCommand request, 
        CancellationToken token)
        where TResult : DistResultBase;
}