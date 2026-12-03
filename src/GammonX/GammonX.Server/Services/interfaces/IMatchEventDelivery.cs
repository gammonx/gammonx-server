using GammonX.Models.Contracts;

using GammonX.Server.Contracts;

namespace GammonX.Server.Services
{
    /// <summary>
    /// Delivers game notifications and manages live group membership.
    /// </summary>
    public interface IMatchEventDelivery
    {
        /// <summary>
        /// Sends an event to the specified human players connection.
        /// </summary>
        /// <typeparam name="T">Type of the event payload.</typeparam>
        /// <param name="connectionId">The connection id of the human player.</param>
        /// <param name="serverEventName">The name of the server event.</param>
        /// <param name="response">The event response contract.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        Task SendToClientAsync<T>(
            string connectionId,
            string serverEventName,
            EventResponseContract<T> response,
            CancellationToken cancellation = default) where T : EventPayloadBase;

        /// <summary>
        /// Sends an event to all live connections in a match group.
        /// </summary>
        /// <typeparam name="T">Type of the event payload.</typeparam>
        /// <param name="groupName">The name of the match group.</param>
        /// <param name="serverEventName">The name of the server event.</param>
        /// <param name="response">The event response contract.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        Task SendToGroupAsync<T>(
            string groupName,
            string serverEventName,
            EventResponseContract<T> response,
            CancellationToken cancellationToken = default) where T : EventPayloadBase;

        /// <summary>
        /// Removes a human player's connection from the match group.
        /// </summary>
        /// <param name="connectionId">The connection id of the human player.</param>
        /// <param name="groupName">The name of the match group.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        Task RemoveFromGroupAsync(
            string connectionId,
            string groupName,
            CancellationToken cancellationToken = default);
    }
}
