using GammonX.Models.Contracts;

using GammonX.Server.Analysis;
using GammonX.Server.Extensions;
using GammonX.Server.Models;
using GammonX.Server.Repository;
using GammonX.Server.Services;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using System.Globalization;

namespace GammonX.Server.Controllers
{
    /// <summary>
    /// Serves live summaries and on-demand analysis to the players of a match; see <c>docs/match-analysis.md</c>.
    /// </summary>
    /// <remarks>
    /// The caller names themselves with the <c>playerId</c> query parameter, which must match the signed-in player.
    /// Only the two players of the match can read an analysis. The detailed game view includes the caller's own decisions.
    /// </remarks>
    [ApiController]
    [Authorize(Policy = "AuthPolicy")]
    [Route("api/[controller]")]
    public class AnalysisController : Controller
    {
        private const string NoHistoryCode = "NO_HISTORY";
        private const string GameNotFoundCode = "GAME_NOT_FOUND";
        private const string PendingCode = "ANALYSIS_PENDING";
        private const string InvalidHistoryCode = "INVALID_HISTORY";
        private const string UnavailableCode = "ANALYSIS_UNAVAILABLE";

        private static readonly TimeSpan RepositoryRetryAfter = TimeSpan.FromSeconds(5);

        private readonly IRepositoryClient _repository;
        private readonly MatchAnalysisService _analyses;
        private readonly IMatchSessionRepository _sessions;
        private readonly AnalysisWorker _games;

        /// <summary>
        /// Initializes a new instance of the <see cref="AnalysisController"/> class.
        /// </summary>
        /// <param name="repository">Reads the stored match history and its players.</param>
        /// <param name="analyses">Provides the analyses.</param>
        /// <param name="sessions">Reads completed games from active matches.</param>
        /// <param name="games">Queues and retrieves completed game analyses.</param>
        public AnalysisController(IRepositoryClient repository, MatchAnalysisService analyses, IMatchSessionRepository sessions, AnalysisWorker games)
        {
            _repository = repository;
            _analyses = analyses;
            _sessions = sessions;
            _games = games;
        }

        /// <summary>
        /// Gets the match analysis: both players' aggregates, their rating changes and the aggregates of every game.
        /// </summary>
        /// <param name="matchId">The analysed match.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <param name="waitForHistory">Whether to wait for publication of the players and history after match end.</param>
        /// <returns>
        /// 200 with a <see cref="MatchAnalysisViewPayload"/>; 202 with <c>Retry-After</c> while publication or analysis is pending;
        /// 403 if the caller is not a player of the match; 404 <c>NO_HISTORY</c> if no history is stored;
        /// 422 <c>INVALID_HISTORY</c> if the history cannot be analysed; 503 <c>ANALYSIS_UNAVAILABLE</c> with
        /// <c>Retry-After</c> on a transient failure.
        /// </returns>
        [HttpGet("matches/{matchId}")]
        public async Task<IActionResult> GetMatchAsync([FromRoute] Guid matchId, [FromQuery] Guid playerId, [FromQuery] bool waitForHistory = false)
        {
            var (failure, ready, history) = await LookupMatchAsync(matchId, playerId, waitForHistory);
            if (failure != null)
            {
                return failure;
            }

            var view = MatchAnalysisViews.ToMatchView(ready!.Analysis!, ready.Version!, history!);
            return Ok(new ResponseContract<MatchAnalysisViewPayload>("OK", view));
        }

        /// <summary>
        /// Gets the match summary right after match end: the event view built from the cached games, before the match is stored.
        /// </summary>
        /// <remarks>
        /// The event view has null rating changes. Without an event view the stored match is returned as by <see cref="GetMatchAsync"/>.
        /// </remarks>
        /// <param name="matchId">The analysed match.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <param name="waitForHistory">Whether to wait for publication of the players and history when no event view exists.</param>
        /// <returns>
        /// 200 with a <see cref="MatchAnalysisViewPayload"/>; 202 with <c>Retry-After</c> while the final game job is pending;
        /// otherwise the answers of <see cref="GetMatchAsync"/>.
        /// </returns>
        [HttpGet("matches/{matchId}/summary")]
        public async Task<IActionResult> GetMatchSummaryAsync([FromRoute] Guid matchId, [FromQuery] Guid playerId,
            [FromQuery] bool waitForHistory = false)
        {
            if (playerId == Guid.Empty || !HttpContext.IsCaller(playerId))
            {
                return Forbid();
            }

            var pending = _games.GetPendingMatch(matchId);
            if (pending != null)
            {
                return playerId == pending.WhiteId || playerId == pending.BlackId
                    ? Pending(MatchAnalysisService.PendingRetryAfter) : Forbid();
            }

            var summary = await _games.GetEventSummaryAsync(matchId, HttpContext.RequestAborted);
            if (summary != null)
            {
                var participant = playerId == summary.White.PlayerId || playerId == summary.Black.PlayerId;
                if (!participant || summary.MatchId != matchId)
                {
                    return Forbid();
                }

                return Ok(new ResponseContract<MatchAnalysisViewPayload>("OK", summary));
            }

            return await GetMatchAsync(matchId, playerId, waitForHistory);
        }

        /// <summary>
        /// Gets the analysis of one game: both players' aggregates and the caller's own decisions.
        /// </summary>
        /// <param name="matchId">The analysed match.</param>
        /// <param name="gameId">The game of the match.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <param name="waitForHistory">Whether to wait for publication of the players and history after match end.</param>
        /// <returns>
        /// 200 with a <see cref="GameAnalysisPayload"/>; 404 <c>GAME_NOT_FOUND</c> if the match has no such game;
        /// otherwise the answers of <see cref="GetMatchAsync"/>.
        /// </returns>
        [HttpGet("matches/{matchId}/games/{gameId}")]
        public async Task<IActionResult> GetGameAsync([FromRoute] Guid matchId, [FromRoute] Guid gameId,
            [FromQuery] Guid playerId, [FromQuery] bool waitForHistory = false)
        {
            return await GetStoredGameAsync(matchId, gameId, playerId, summary: false, waitForHistory);
        }

        /// <summary>
        /// Gets both players' aggregates for a completed game, including between rounds of an active match.
        /// </summary>
        /// <param name="matchId">The owning match.</param>
        /// <param name="gameId">The completed game.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <param name="waitForHistory">Whether to keep polling while a just-ended match is being stored.</param>
        /// <returns>
        /// 200 with a <see cref="GameAnalysisPayload"/> containing only aggregates; 404 <c>GAME_NOT_FOUND</c>
        /// if the game is missing or unfinished; otherwise the answers of <see cref="GetMatchAsync"/>.
        /// </returns>
        [HttpGet("matches/{matchId}/games/{gameId}/summary")]
        public async Task<IActionResult> GetGameSummaryAsync([FromRoute] Guid matchId, [FromRoute] Guid gameId,
            [FromQuery] Guid playerId, [FromQuery] bool waitForHistory = false)
        {
            if (playerId == Guid.Empty || !HttpContext.IsCaller(playerId))
            {
                return Forbid();
            }

            if (matchId == Guid.Empty || gameId == Guid.Empty)
            {
                return GameNotFound();
            }

            var cancellationToken = HttpContext.RequestAborted;
            GameAnalysisPayload? cached;
            try
            {
                cached = await _games.GetGameAsync(matchId, gameId, cancellationToken);
            }
            catch (AnalysisUnavailableException exception)
            {
                return Unavailable(exception.RetryAfter);
            }

            if (cached != null)
            {
                var isParticipant = cached.White.PlayerId == playerId || cached.Black.PlayerId == playerId;
                return isParticipant ? GameResponse(cached, playerId, summary: true) : Forbid();
            }

            IMatchSessionModel? match;
            try
            {
                match = await _sessions.GetAsync(matchId, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Serilog.Log.Warning(exception, "Reading the live session for analysis of match {MatchId} failed.", matchId);
                return Unavailable(RepositoryRetryAfter);
            }

            if (match == null)
            {
                return await GetStoredGameAsync(matchId, gameId, playerId, summary: true, waitForHistory);
            }

            if (match.Player1.Id != playerId && match.Player2.Id != playerId)
            {
                return Forbid();
            }

            if (_games.IsPending(matchId, gameId))
            {
                return Pending(MatchAnalysisService.PendingRetryAfter);
            }

            var job = GameAnalysisJob.FromSession(match, gameId);
            if (job == null)
            {
                return GameNotFound();
            }

            var failure = _games.TakeGameFailure(matchId, gameId);
            return failure switch
            {
                InvalidDataException invalid => Error(StatusCodes.Status422UnprocessableEntity, InvalidHistoryCode, invalid.Message),
                AnalysisUnavailableException unavailable => Unavailable(unavailable.RetryAfter),
                null when _games.TryEnqueueGame(job) => Pending(MatchAnalysisService.PendingRetryAfter),
                _ => Unavailable(RepositoryRetryAfter),
            };
        }

        private async Task<IActionResult> GetStoredGameAsync(Guid matchId, Guid gameId, Guid playerId, bool summary, bool waitForHistory)
        {
            var (failure, ready, _) = await LookupMatchAsync(matchId, playerId, waitForHistory);
            if (failure != null)
            {
                return failure;
            }

            var game = ready!.Analysis!.Games.FirstOrDefault(candidate => candidate.GameId == gameId);
            return game == null ? GameNotFound() : GameResponse(game, playerId, summary);
        }

        private async Task<(IActionResult? Failure, MatchAnalysisLookup? Ready, MatchHistoryResponseContract? History)> LookupMatchAsync(
            Guid matchId,
            Guid playerId,
            bool waitForHistory)
        {
            var cancellationToken = HttpContext.RequestAborted;
            if (playerId == Guid.Empty || !HttpContext.IsCaller(playerId))
            {
                return (Forbid(), null, null);
            }

            var history = await _repository.GetMatchHistoryAsync(matchId, cancellationToken);
            if (history == null)
            {
                return (Unavailable(RepositoryRetryAfter), null, null);
            }

            // The match-end event can arrive before both stored participant records are visible.
            if (waitForHistory && history.Players.Count < 2)
            {
                return (Pending(MatchAnalysisService.PendingRetryAfter), null, null);
            }

            // the stored match items name the players; nobody else may open the analysis
            var isParticipant = history.Players.Any(player => player.PlayerId == playerId);
            if (!isParticipant)
            {
                return (Forbid(), null, null);
            }

            if (!history.Found || string.IsNullOrEmpty(history.Data))
            {
                if (waitForHistory)
                {
                    return (Pending(MatchAnalysisService.PendingRetryAfter), null, null);
                }

                return (Error(StatusCodes.Status404NotFound, NoHistoryCode, "No history is stored for the match."), null, null);
            }

            var lookup = await _analyses.GetMatchAsync(history, cancellationToken);
            var failure = lookup.State switch
            {
                MatchAnalysisState.Ready => null,
                MatchAnalysisState.Pending => Pending(lookup.RetryAfter!.Value),
                MatchAnalysisState.Invalid => Error(StatusCodes.Status422UnprocessableEntity, InvalidHistoryCode, lookup.Error!),
                _ => Unavailable(lookup.RetryAfter!.Value)
            };
            return (failure, lookup, history);
        }

        private IActionResult GameResponse(GameAnalysisPayload game, Guid playerId, bool summary)
        {
            var view = summary ? MatchAnalysisViews.ToGameSummary(game) : MatchAnalysisViews.ToGameView(game, playerId);
            return Ok(new ResponseContract<GameAnalysisPayload>("OK", view));
        }

        private ObjectResult GameNotFound()
        {
            return Error(StatusCodes.Status404NotFound, GameNotFoundCode, "The match has no game with the given id.");
        }

        private ObjectResult Pending(TimeSpan retryAfter)
        {
            SetRetryAfter(retryAfter);
            return Error(StatusCodes.Status202Accepted, PendingCode, "The analysis is running.", "PENDING");
        }

        private ObjectResult Unavailable(TimeSpan retryAfter)
        {
            SetRetryAfter(retryAfter);
            return Error(StatusCodes.Status503ServiceUnavailable, UnavailableCode, "The analysis is temporarily unavailable.");
        }

        private void SetRetryAfter(TimeSpan retryAfter)
        {
            var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
            Response.Headers.RetryAfter = Math.Max(1, seconds).ToString(CultureInfo.InvariantCulture);
        }

        private ObjectResult Error(int statusCode, string code, string message, string type = "ERROR")
        {
            var payload = new RequestErrorPayload(code, message);
            return StatusCode(statusCode, new ResponseContract<RequestErrorPayload>(type, payload));
        }
    }
}
