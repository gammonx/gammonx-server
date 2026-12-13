using GammonX.Models.Contracts;

using GammonX.Server.Analysis;
using GammonX.Server.Extensions;
using GammonX.Server.Repository;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using System.Globalization;

namespace GammonX.Server.Controllers
{
    /// <summary>
    /// Serves the on-demand match analysis to the players of a match; see <c>docs/match-analysis.md</c>.
    /// </summary>
    /// <remarks>
    /// The caller names themselves with the <c>playerId</c> query parameter, which must match the signed-in player.
    /// Only the two players of the match get an answer. Each sees their own decisions and the opponent's aggregates.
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

        /// <summary>
        /// Initializes a new instance of the <see cref="AnalysisController"/> class.
        /// </summary>
        /// <param name="repository">Reads the stored match history and its players.</param>
        /// <param name="analyses">Provides the analyses.</param>
        public AnalysisController(IRepositoryClient repository, MatchAnalysisService analyses)
        {
            _repository = repository;
            _analyses = analyses;
        }

        /// <summary>
        /// Gets the match analysis: both players' aggregates, their rating changes and the aggregates of every game.
        /// </summary>
        /// <param name="matchId">The analysed match.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <returns>
        /// 200 with a <see cref="MatchAnalysisViewPayload"/>; 202 with <c>Retry-After</c> while the analysis runs;
        /// 403 if the caller is not a player of the match; 404 <c>NO_HISTORY</c> if no history is stored;
        /// 422 <c>INVALID_HISTORY</c> if the history cannot be analysed; 503 <c>ANALYSIS_UNAVAILABLE</c> with
        /// <c>Retry-After</c> on a transient failure.
        /// </returns>
        [HttpGet("matches/{matchId}")]
        public async Task<IActionResult> GetMatchAsync([FromRoute] Guid matchId, [FromQuery] Guid playerId)
        {
            var (failure, ready, history) = await LookupAsync(matchId, playerId);
            if (failure != null)
            {
                return failure;
            }

            var view = MatchAnalysisViews.ToMatchView(ready!.Analysis!, ready.Version!, history!);
            return Ok(new ResponseContract<MatchAnalysisViewPayload>("OK", view));
        }

        /// <summary>
        /// Gets the analysis of one game: both players' aggregates and the caller's own decisions.
        /// </summary>
        /// <param name="matchId">The analysed match.</param>
        /// <param name="gameId">The game of the match.</param>
        /// <param name="playerId">The calling player; they must have played the match.</param>
        /// <returns>
        /// 200 with a <see cref="GameAnalysisPayload"/>; 404 <c>GAME_NOT_FOUND</c> if the match has no such game;
        /// otherwise the answers of <see cref="GetMatchAsync"/>.
        /// </returns>
        [HttpGet("matches/{matchId}/games/{gameId}")]
        public async Task<IActionResult> GetGameAsync([FromRoute] Guid matchId, [FromRoute] Guid gameId, [FromQuery] Guid playerId)
        {
            var (failure, ready, _) = await LookupAsync(matchId, playerId);
            if (failure != null)
            {
                return failure;
            }

            var game = ready!.Analysis!.Games.FirstOrDefault(candidate => candidate.GameId == gameId);
            if (game == null)
            {
                return Error(StatusCodes.Status404NotFound, GameNotFoundCode, "The match has no game with the given id.");
            }

            var view = MatchAnalysisViews.ToGameView(game, playerId);
            return Ok(new ResponseContract<GameAnalysisPayload>("OK", view));
        }

        private async Task<(IActionResult? Failure, MatchAnalysisLookup? Ready, MatchHistoryResponseContract? History)> LookupAsync(
            Guid matchId,
            Guid playerId)
        {
            var cancellationToken = HttpContext.RequestAborted;
            if (!HttpContext.IsCaller(playerId))
            {
                return (Forbid(), null, null);
            }

            var history = await _repository.GetMatchHistoryAsync(matchId, cancellationToken);
            if (history == null)
            {
                return (Unavailable(RepositoryRetryAfter), null, null);
            }

            // the stored match items name the players; nobody else may open the analysis
            var isParticipant = playerId != Guid.Empty && history.Players.Any(player => player.PlayerId == playerId);
            if (!isParticipant)
            {
                return (Forbid(), null, null);
            }

            if (!history.Found || string.IsNullOrEmpty(history.Data))
            {
                return (Error(StatusCodes.Status404NotFound, NoHistoryCode, "No history is stored for the match."), null, null);
            }

            var lookup = await _analyses.GetAsync(history, cancellationToken);
            var failure = lookup.State switch
            {
                MatchAnalysisState.Ready => null,
                MatchAnalysisState.Pending => Pending(lookup.RetryAfter!.Value),
                MatchAnalysisState.Invalid => Error(StatusCodes.Status422UnprocessableEntity, InvalidHistoryCode, lookup.Error!),
                _ => Unavailable(lookup.RetryAfter!.Value)
            };
            return (failure, lookup, history);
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
