using GammonX.Server.Services;

using Microsoft.AspNetCore.Mvc.Filters;

namespace GammonX.Server.Controllers
{
    /// <summary>
    /// Reports authorized controller requests as game service activity to the <see cref="WorkerActivityGate"/>.
    /// </summary>
    /// <remarks>
    /// Action filters run after authorization, so rejected requests do not wake the workers. Health checks are mapped
    /// as endpoints outside MVC and never reach this filter.
    /// </remarks>
    /// <param name="activity">The gate that keeps the background workers running.</param>
    internal sealed class WorkerActivityActionFilter(WorkerActivityGate activity) : IAsyncActionFilter
    {
        /// <inheritdoc />
        public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            activity.Signal();
            return next();
        }
    }
}
