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

                var ticket = await matchMakingService.JoinQueueAsync(req.PlayerId, queueKey, HttpContext.RequestAborted);
                // Clients expect a queue ID from every join, even for an immediately paired bot lobby;
                // the first status poll then returns the match ID.
                var payload = ticket.ToPayload();
                var response = new ResponseContract<RequestTicketPayload>("OK", payload);
                return Ok(response);
            }
            catch (Exception e) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                return MatchmakingError("JOIN_ERROR", e);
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
                if (await matchMakingService.FindPendingAsync(req.PlayerId, queueId, renew: false, HttpContext.RequestAborted) is { } ticket &&
                    await matchMakingService.LeaveQueueAsync(ticket, HttpContext.RequestAborted))
                {
                    var payload = ticket.ToPayload();
                    payload.Status = TicketStatus.Discarded;
                    var response = new ResponseContract<RequestTicketPayload>("OK", payload);
                    return Ok(response);
                }
                if (await matchMakingService.FindParticipantMatchAsync(req.PlayerId, queueId, HttpContext.RequestAborted) is Guid matchId)
                {
                    // Clients cancel their queue ID when they leave the matchmaking view, also after a poll returned the match.
                    // That cancel must keep the lobby the client is about to connect to; only the match ID abandons it.
                    var cancelsTicket = queueId != matchId;
                    if (cancelsTicket)
                    {
                        var lobbyCreated = new RequestErrorPayload("QUEUE_ERROR", "Unable to cancel the ticket. The match lobby was already created.");
                        var lobbyCreatedResponse = new ResponseContract<RequestErrorPayload>("ERROR", lobbyCreated);
                        return BadRequest(lobbyCreatedResponse);
                    }

                    // Before the start, cancelling the match abandons the lobby for both players so neither stays reserved.
                    var lobbyCleanup = _serviceProvider.GetRequiredService<LobbyCleanupService>();
                    if (await lobbyCleanup.TryCancelUnstartedAsync(matchId, HttpContext.RequestAborted))
                    {
                        var payload = new RequestTicketPayload { QueueId = queueId, MatchId = matchId, Status = TicketStatus.Discarded };
                        var response = new ResponseContract<RequestTicketPayload>("OK", payload);
                        return Ok(response);
                    }

                    var payloadError = new RequestErrorPayload("QUEUE_ERROR", "Unable to cancel the ticket. The match has already started.");
                    var responseError = new ResponseContract<RequestErrorPayload>("ERROR", payloadError);
                    return BadRequest(responseError);
                }

                var error = new RequestErrorPayload("QUEUE_ERROR", "No ticket found with the given queue id");
                return BadRequest(new ResponseContract<RequestErrorPayload>("ERROR", error));
            }
            catch (Exception e) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                return MatchmakingError("QUEUE_ERROR", e);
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
                if (await matchMakingService.FindPendingAsync(req.PlayerId, queueId, renew: true, HttpContext.RequestAborted) is { } ticket)
                {
                    var payload = ticket.ToPayload();
                    var response = new ResponseContract<RequestTicketPayload>("OK", payload);
                    return Ok(response);
                }

                if (await matchMakingService.FindParticipantMatchAsync(req.PlayerId, queueId, HttpContext.RequestAborted) is Guid matchId)
                {
                    var payload = Matched(matchId);
                    var response = new ResponseContract<RequestTicketPayload>("OK", payload);
                    
                    return Ok(response);
                }

                var payloadError = new RequestErrorPayload("QUEUE_ERROR", "No ticket or match lobby found with the given queue id");
                var responseError = new ResponseContract<RequestErrorPayload>("ERROR", payloadError);
                
                return BadRequest(responseError);
            }
            catch (Exception e) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                return MatchmakingError("QUEUE_ERROR", e);
            }
        }

        private IActionResult MatchmakingError(string code, Exception error)
        {
            if (error is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException)
            {
                var unavailable = new RequestErrorPayload(code, "The matchmaking service is temporarily unavailable.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ResponseContract<RequestErrorPayload>("ERROR", unavailable));
            }

            return BadRequest(new ResponseContract<RequestErrorPayload>("ERROR", new RequestErrorPayload(code, error.Message)));
        }

        private static RequestTicketPayload Matched(Guid matchId)
        {
            return new() { MatchId = matchId, Status = TicketStatus.OpponentFound };
        }

        private bool IsCaller(Guid playerId)
        {
            var user = HttpContext.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                // The development policy permits callers without a signed-in identity.
                return true;
            }

            var claim = user.FindFirst("playerId") ?? user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");

            return Guid.TryParse(claim?.Value, out var caller) && caller == playerId;
        }
    }
}
