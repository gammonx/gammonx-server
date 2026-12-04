using GammonX.Diagnostics.Server;

using GammonX.Models.Contracts;

using GammonX.Server.Bot;
using GammonX.Server.Contracts;

using Microsoft.AspNetCore.SignalR;

namespace GammonX.Server.Services;

/// <inheritdoc />
internal sealed class MatchEventDelivery(IHubContext<MatchLobbyHub> hubContext, IPlayerConnectionRepository connections) : IDeadlineEventDelivery
{
    /// <inheritdoc />
    public (string ConnectionId, Guid ConnectionGeneration)? FindDeadlineRecipient(Guid playerId)
    {
        var connection = connections.Get(playerId);
        if (connection is { IsBot: false, ConnectionId.Length: > 0, DeadlineConnectionGeneration: Guid generation })
        {
            return (connection.ConnectionId, generation);
        }

        return null;
    }

    /// <inheritdoc />
    public async Task SendToClientAsync<T>(
        string connectionId,
        string serverEventName,
        EventResponseContract<T> response,
        CancellationToken cancellation = default) where T : EventPayloadBase
    {
        if (string.IsNullOrEmpty(connectionId) || string.Equals(connectionId, WellKnownBotPlayers.ConnectionId, StringComparison.Ordinal))
        {
            return;
        }

        using var measurement = ServerMetrics.Measure(ServerMetrics.ExternalDuration, "signalr.send");
        await hubContext.Clients.Client(connectionId).SendAsync(serverEventName, response, cancellation);
    }

    /// <inheritdoc />
    public async Task SendToGroupAsync<T>(
        string groupName,
        string serverEventName,
        EventResponseContract<T> response,
        CancellationToken cancellationToken = default) where T : EventPayloadBase
    {
        using var measurement = ServerMetrics.Measure(ServerMetrics.ExternalDuration, "signalr.send");
        await hubContext.Clients.Group(groupName).SendAsync(serverEventName, response, cancellationToken);
    }

    /// <inheritdoc />
    public async Task RemoveFromGroupAsync(
        string connectionId,
        string groupName,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(connectionId, WellKnownBotPlayers.ConnectionId, StringComparison.Ordinal))
        {
            return;
        }

        await hubContext.Groups.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);
    }
}
