using System.Security.Claims;

namespace GammonX.Server.Extensions
{
    /// <summary>
    /// Provides caller checks for HTTP requests.
    /// </summary>
    public static class HttpContextExtensions
    {
        /// <summary>
        /// Gets a value indicating whether the signed-in caller is the given player.
        /// </summary>
        /// <remarks>
        /// The development policy permits callers without a signed-in identity; they pass the check.
        /// </remarks>
        /// <param name="context">The context of the request.</param>
        /// <param name="playerId">The player the request acts for.</param>
        /// <returns><c>true</c> if the caller is <paramref name="playerId"/> or not signed in; otherwise <c>false</c>.</returns>
        public static bool IsCaller(this HttpContext context, Guid playerId)
        {
            var user = context.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                return true;
            }

            var claim = user.FindFirst("playerId") ?? user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");

            return Guid.TryParse(claim?.Value, out var caller) && caller == playerId;
        }
    }
}
