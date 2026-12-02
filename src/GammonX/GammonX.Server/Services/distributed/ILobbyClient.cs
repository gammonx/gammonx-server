using GammonX.Models.Contracts;

/// <summary>
/// Executes domain operations through the authenticated lobby gateway.
/// </summary>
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