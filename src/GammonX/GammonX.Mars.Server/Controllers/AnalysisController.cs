using GammonX.Engine.Analysis;

using GammonX.Mars.NN.Analysis;

using GammonX.Mars.Server.Contracts;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History;
using GammonX.Models.History.MAT;

using Microsoft.AspNetCore.Mvc;

namespace GammonX.Mars.Server.Controllers;

/// <summary>
/// Analyses played games; see <c>docs/match-analysis.md</c>.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AnalysisController : ControllerBase
{
    private const string InvalidHistoryCode = "INVALID_HISTORY";
    private const string BusyCode = "ANALYSIS_BUSY";

    private readonly GameAnalyzer _analyzer;
    private readonly IMatchReplayService _replayService;
    private readonly AnalysisLimiter _limiter;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnalysisController"/> class.
    /// </summary>
    /// <param name="analyzer">Grades the replayed decisions.</param>
    /// <param name="replayService">Replays the game history.</param>
    /// <param name="limiter">Bounds the concurrent analyses.</param>
    public AnalysisController(GameAnalyzer analyzer, IMatchReplayService replayService, AnalysisLimiter limiter)
    {
        _analyzer = analyzer;
        _replayService = replayService;
        _limiter = limiter;
    }

    /// <summary>
    /// Gets the analysis version the server currently grades with.
    /// </summary>
    /// <returns>200 with an <see cref="AnalysisVersionPayload"/>; callers key cached analyses with it.</returns>
    [HttpGet("version")]
    public IActionResult GetVersion()
    {
        var payload = new AnalysisVersionPayload { Version = _analyzer.Version };
        return Ok(new ResponseContract<AnalysisVersionPayload>("OK", payload));
    }

    /// <summary>
    /// Analyses one game.
    /// </summary>
    /// <param name="request">The compressed game history and the match state before the game.</param>
    /// <param name="cancellationToken">Cancels the analysis when the client disconnects.</param>
    /// <returns>
    /// 200 with a <see cref="GameAnalysisPayload"/>; 400 if the history cannot be decoded or replayed; 503 with
    /// <c>Retry-After</c> if no analysis slot became free in time.
    /// </returns>
    [HttpPost("game")]
    public async Task<IActionResult> AnalyzeGameAsync([FromBody] AnalyzeGameRequestContract request, CancellationToken cancellationToken)
    {
        // decoding and replaying are cheap, so invalid requests are rejected without waiting for a slot
        GameReplay replay;
        try
        {
            var history = DecodeGame(request.History, request.Format);
            var context = new GameReplayContext
            {
                MatchLength = request.MatchLength,
                WhitePoints = request.WhitePoints,
                BlackPoints = request.BlackPoints,
            };
            replay = _replayService.ReplayGame(history, context, cancellationToken);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException)
        {
            return InvalidHistory(exception);
        }

        using var slot = await _limiter.TryEnterAsync(cancellationToken);
        if (slot == null)
        {
            return Busy();
        }

        var analysis = await _analyzer.AnalyzeAsync(replay, cancellationToken);
        return Ok(new ResponseContract<GameAnalysisPayload>("OK", analysis.ToPayload()));
    }

    /// <summary>
    /// Analyses the requested games of a match.
    /// </summary>
    /// <remarks>
    /// Each game takes its own analysis slot, so a single-game request can run between the games of a match.
    /// </remarks>
    /// <param name="request">The compressed match history, the match length and the optional game selection.</param>
    /// <param name="cancellationToken">Cancels the analysis when the client disconnects.</param>
    /// <returns>
    /// 200 with a <see cref="MatchAnalysisPayload"/>; 400 if the history cannot be decoded or replayed; 503 with
    /// <c>Retry-After</c> if no analysis slot became free in time for one of the games.
    /// </returns>
    [HttpPost("match")]
    public async Task<IActionResult> AnalyzeMatchAsync([FromBody] AnalyzeMatchRequestContract request, CancellationToken cancellationToken)
    {
        MatchReplay replay;
        try
        {
            var history = DecodeMatch(request.History, request.Format);
            var gameIds = request.GameIds?.ToHashSet();
            if (gameIds != null && (gameIds.Count == 0 || !gameIds.IsSubsetOf(history.Games.Select(game => game.Id))))
            {
                throw new FormatException("Select at least one game from this match.");
            }

            replay = _replayService.ReplayMatch(history, request.MatchLength, cancellationToken, gameIds);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException)
        {
            return InvalidHistory(exception);
        }

        var games = new List<GameAnalysisPayload>(replay.Games.Count);
        foreach (var game in replay.Games)
        {
            using var slot = await _limiter.TryEnterAsync(cancellationToken);
            if (slot == null)
            {
                return Busy();
            }

            var analysis = await _analyzer.AnalyzeAsync(game, cancellationToken);
            games.Add(analysis.ToPayload());
        }

        var payload = MatchAnalysisPayload.FromGames(replay.MatchId, games.ToArray());
        return Ok(new ResponseContract<MatchAnalysisPayload>("OK", payload));
    }

    private BadRequestObjectResult InvalidHistory(Exception exception)
    {
        var payload = new RequestErrorPayload(InvalidHistoryCode, exception.Message);
        return BadRequest(new ResponseContract<RequestErrorPayload>("ERROR", payload));
    }

    private ObjectResult Busy()
    {
        Response.Headers.RetryAfter = ((int)Math.Ceiling(_limiter.QueueTimeout.TotalSeconds)).ToString();
        var payload = new RequestErrorPayload(BusyCode, "All analysis slots are busy.");
        return StatusCode(StatusCodes.Status503ServiceUnavailable, new ResponseContract<RequestErrorPayload>("ERROR", payload));
    }

    private static IParsedGameHistory DecodeGame(string history, HistoryFormat format)
    {
        var game = new MATParser().ParseGame(DecodeText(history, format));
        EnsureComplete(game);
        return game;
    }

    private static IParsedMatchHistory DecodeMatch(string history, HistoryFormat format)
    {
        var match = new MATParser().ParseMatch(DecodeText(history, format));
        if (match.Games.Count == 0 || match.Player1Id == Guid.Empty || match.Player2Id == Guid.Empty)
        {
            throw new FormatException("The match history has no games or players.");
        }

        foreach (var game in match.Games)
        {
            EnsureComplete(game);
        }

        return match;
    }

    private static string DecodeText(string history, HistoryFormat format)
    {
        if (format != HistoryFormat.MAT)
        {
            throw new FormatException($"History format '{format}' is not supported.");
        }

        return new MATParser().DecodeBinary(Convert.FromBase64String(history));
    }

    private static void EnsureComplete(IParsedGameHistory game)
    {
        var isComplete = game.Modus != GameModus.Unknown && game.Player1Id != Guid.Empty && game.Player2Id != Guid.Empty;
        if (!isComplete)
        {
            throw new FormatException("A game of the history has no game modus or players.");
        }
    }
}
