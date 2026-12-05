using Microsoft.AspNetCore.SignalR;

namespace GammonX.Server.Services;

/// <summary>
/// Reports SignalR connects, disconnects and hub method calls as game service activity to the <see cref="WorkerActivityGate"/>.
/// </summary>
/// <param name="activity">The gate that keeps the background workers running.</param>
internal sealed class WorkerActivityHubFilter(WorkerActivityGate activity) : IHubFilter
{
    /// <inheritdoc />
    public ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        activity.Signal();
        return next(invocationContext);
    }

    /// <inheritdoc />
    public Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        activity.Signal();
        return next(context);
    }

    /// <inheritdoc />
    public Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        // A disconnect registers a reconnect deadline that a running deadline worker must resolve.
        activity.Signal();
        return next(context, exception);
    }
}
