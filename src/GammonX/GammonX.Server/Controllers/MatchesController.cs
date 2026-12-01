using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Models;
using GammonX.Server.Services;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using System.Security.Claims;

namespace GammonX.Server.Controllers
{
    [ApiController]
    [Authorize(Policy = "AuthPolicy")]
    [Route("api/[controller]")]
    public class MatchesController : Controller
    {
        private readonly IServiceProvider _serviceProvider;

        public MatchesController(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        [HttpGet]
        public IActionResult Get()
        {
            return Ok();
        }

        [HttpPost("join")]
        public async Task<IActionResult> JoinAsync([FromBody] JoinRequest req)
        {
            try
            {
                var queueKey = new QueueKey(req.MatchVariant, req.MatchModus, req.MatchType, req.BotLevel ?? BotLevel.Unknown);
                var matchMakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(queueKey.MatchModus);
                if (!IsCaller(req.PlayerId))
                {
                    return Forbid();
                }
                var queueEntry = await matchMakingService.JoinQueueAsync(req.PlayerId, queueKey);
                
                RequestQueueEntryPayload payload;
                if (req.MatchModus == MatchModus.Bot && await matchMakingService.FindParticipantMatchAsync(req.PlayerId, queueEntry.Id) is Guid matchId)
                {
                    // we can directly return a proper match lobby id for bot modus joins
                    payload = Matched(matchId);
                }
                else
                {
                    payload = queueEntry.ToPayload();
                }

                var response = new ResponseContract<RequestQueueEntryPayload>("OK", payload);
                return Ok(response);
            }
            catch (Exception e)
            {
                var payload = new RequestErrorPayload("JOIN_ERROR", e.Message);
                var response = new ResponseContract<RequestErrorPayload>("ERROR", payload);
                return BadRequest(response);
            }
        }

        [HttpPost("queues/{queueId}/cancel")]
        public async Task<IActionResult> CancelAsync([FromRoute] Guid queueId, [FromBody] StatusRequest req)
        {
            try
            {
                var matchMakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(req.MatchModus);
                if (!IsCaller(req.PlayerId))
                {
                    return Forbid();
                }
                if (await matchMakingService.FindPendingAsync(req.PlayerId, queueId, renew: false) is { } queueEntry &&
                    await matchMakingService.LeaveQueueAsync(queueEntry))
                {
                    var payload = queueEntry.ToPayload();
                    payload.Status = QueueEntryStatus.Discarded;
                    var response = new ResponseContract<RequestQueueEntryPayload>("OK", payload);
                    return Ok(response);
                }
                if (await matchMakingService.FindParticipantMatchAsync(req.PlayerId, queueId) != null)
                {
                    var payloadError = new RequestErrorPayload("QUEUE_ERROR", "Unable to cancel the queue entry. Matchlobby was already created");
                    var responseError = new ResponseContract<RequestErrorPayload>("ERROR", payloadError);
                    return BadRequest(responseError);
                }

                var error = new RequestErrorPayload("QUEUE_ERROR", "No queue entry found with the given queue id");
                return BadRequest(new ResponseContract<RequestErrorPayload>("ERROR", error));
            }
            catch (Exception e)
            {
                var payload = new RequestErrorPayload("QUEUE_ERROR", e.Message);
                var response = new ResponseContract<RequestErrorPayload>("ERROR", payload);
                return BadRequest(response);
            }
        }

        [HttpPost("queues/{queueId}")]
        public async Task<IActionResult> GetStatusAsync([FromRoute] Guid queueId, [FromBody] StatusRequest req)
        {
            try
            {
                var matchMakingService = _serviceProvider.GetRequiredKeyedService<IMatchmakingService>(req.MatchModus);
                // A missing pending entry can already have a published lobby under the same ID.
                if (!IsCaller(req.PlayerId))
                {
                    return Forbid();
                }
                if (await matchMakingService.FindPendingAsync(req.PlayerId, queueId, renew: true) is { } queueEntry)
                {
                    var payload = queueEntry.ToPayload();
                    var response = new ResponseContract<RequestQueueEntryPayload>("OK", payload);
                    return Ok(response);
                }

                if (await matchMakingService.FindParticipantMatchAsync(req.PlayerId, queueId) is Guid matchId)
                {
                    var payload = Matched(matchId);
                    var response = new ResponseContract<RequestQueueEntryPayload>("OK", payload);
                    
                    return Ok(response);
                }

                var payloadError = new RequestErrorPayload("QUEUE_ERROR", "No queue entry or match lobby found with the given queue id");
                var responseError = new ResponseContract<RequestErrorPayload>("ERROR", payloadError);
                
                return BadRequest(responseError);
            }
            catch (Exception e)
            {
                var payload = new RequestErrorPayload("QUEUE_ERROR", e.Message);
                var response = new ResponseContract<RequestErrorPayload>("ERROR", payload);
                return BadRequest(response);
            }
        }

        private static RequestQueueEntryPayload Matched(Guid matchId)
        {
            return new() { MatchId = matchId, Status = QueueEntryStatus.OpponentFound };
        }

        private bool IsCaller(Guid playerId)
        {
            var user = HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                // The development policy permits callers without a signed-in identity.
                return true;
            }

            var claim = user.FindFirst("playerId") ?? user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");

            return Guid.TryParse(claim?.Value, out var caller) && caller == playerId;
        }
    }
}
