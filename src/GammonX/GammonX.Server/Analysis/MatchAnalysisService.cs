using GammonX.Diagnostics.Server;
using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History;
using GammonX.Models.History.MAT;

using System.Collections.Concurrent;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Analysis;

/// <summary>
/// Provides match analyses on demand, reusing cached game analyses and analysing missing games in the background.
/// </summary>
/// <remarks>
/// <para>A request that finds no cached analysis starts a run and is answered <see cref="MatchAnalysisState.Pending"/>;
/// later requests for the same match and version join that run. Runs are tracked per game server instance.</para>
/// <para>A finished run answers its requests for <see cref="CompletedRetention"/>, so both players are served even
/// if the analysis could not be cached. A failed run is reported to one request and then forgotten, so the next
/// request starts a new run.</para>
/// </remarks>
public sealed class MatchAnalysisService
{
    private static readonly TimeSpan UnavailableRetryAfter = TimeSpan.FromSeconds(5);

    private readonly IMatchAnalysisClient _analysisClient;
    private readonly IAnalysisCache _cache;
    private readonly AnalysisWorker _games;
    private readonly TimeProvider _clock;
    private readonly CancellationToken _stopping;
    private readonly ConcurrentDictionary<(Guid MatchId, string Version), AnalysisRun> _runs = new();

    /// <summary>
    /// Gets how long a client waits before it asks again for a running analysis.
    /// </summary>
    public static TimeSpan PendingRetryAfter { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets how long a finished run keeps answering requests after it completed.
    /// </summary>
    public static TimeSpan CompletedRetention { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Initializes a new instance of the <see cref="MatchAnalysisService"/> class.
    /// </summary>
    /// <param name="analysisClient">Runs the analyses and provides their version.</param>
    /// <param name="cache">Caches the analyses.</param>
    /// <param name="games">Shares live game analyses with the match analysis.</param>
    /// <param name="clock">Provides the current time.</param>
    /// <param name="lifetime">Cancels running analyses when the host stops.</param>
    public MatchAnalysisService(
        IMatchAnalysisClient analysisClient, 
        IAnalysisCache cache, 
        AnalysisWorker games,
        TimeProvider clock, 
        IHostApplicationLifetime lifetime)
    {
        _analysisClient = analysisClient;
        _cache = cache;
        _games = games;
        _clock = clock;
        _stopping = lifetime.ApplicationStopping;
    }

    /// <summary>
    /// Gets the analysis of a match, or starts it.
    /// </summary>
    /// <param name="history">The stored history and context of the match; <see cref="MatchHistoryResponseContract.Found"/> must be set.</param>
    /// <param name="cancellationToken">Cancels the lookup; a started run continues.</param>
    /// <returns>The analysis, or the state of its run.</returns>
    public async Task<MatchAnalysisLookup> GetMatchAsync(MatchHistoryResponseContract history, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);

        RemoveExpiredRuns();

        string version;
        try
        {
            version = await _games.GetVersionAsync(cancellationToken);
        }
        catch (AnalysisUnavailableException exception)
        {
            Serilog.Log.Warning(exception, "The analysis version could not be read.");
            return MatchAnalysisLookup.Unavailable(exception.RetryAfter);
        }

        var key = (history.MatchId, version);
        if (_runs.TryGetValue(key, out var run))
        {
            return Observe(key, run, version);
        }

        var cached = await _cache.GetMatchAsync(history.MatchId, version, cancellationToken);
        if (cached != null)
        {
            return MatchAnalysisLookup.Ready(cached, version);
        }

        var created = new AnalysisRun();
        run = _runs.GetOrAdd(key, created);
        var isNewRun = ReferenceEquals(run, created);
        if (isNewRun)
        {
            _ = Task.Run(() => RunAsync(history, version, created), CancellationToken.None);
        }

        return MatchAnalysisLookup.Pending(PendingRetryAfter);
    }

    private MatchAnalysisLookup Observe((Guid MatchId, string Version) key, AnalysisRun run, string version)
    {
        var completion = run.Completion;
        if (!completion.IsCompleted)
        {
            return MatchAnalysisLookup.Pending(PendingRetryAfter);
        }

        if (completion.IsCompletedSuccessfully)
        {
            return MatchAnalysisLookup.Ready(completion.Result, version);
        }

        // a failure is reported once; the next request starts a new run
        _runs.TryRemove(KeyValuePair.Create(key, run));
        var failure = completion.Exception?.GetBaseException();
        return failure switch
        {
            InvalidDataException invalid => MatchAnalysisLookup.Invalid(invalid.Message),
            AnalysisUnavailableException unavailable => MatchAnalysisLookup.Unavailable(unavailable.RetryAfter),
            _ => MatchAnalysisLookup.Unavailable(UnavailableRetryAfter)
        };
    }

    private async Task RunAsync(MatchHistoryResponseContract history, string version, AnalysisRun run)
    {
        try
        {
            var analysis = await AnalyzeMatchAsync(history, version);

            // the run completes after the write, so a request that sees it completed also finds the cache entry
            await _cache.SetMatchAsync(history.MatchId, version, analysis, _stopping);
            run.Complete(analysis, _clock.GetUtcNow());
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The analysis of match {MatchId} failed.", history.MatchId);
            run.Fail(exception, _clock.GetUtcNow());
        }
    }

    private async Task<MatchAnalysisPayload> AnalyzeMatchAsync(MatchHistoryResponseContract history, string version)
    {
        var match = ParseHistory(history);
        var games = new Dictionary<Guid, GameAnalysisPayload>();
        foreach (var game in match.Games)
        {
            var cached = await _games.GetGameForMatchAsync(history.MatchId, game.Id, version, _stopping);
            if (cached != null && MatchesHistory(game, cached))
            {
                games.Add(game.Id, cached);
            }
        }

        var missingGameIds = match.Games.Where(game => !games.ContainsKey(game.Id)).Select(game => game.Id).ToArray();
        if (missingGameIds.Length > 0)
        {
            ServerMetrics.AnalysisMisses.Add(missingGameIds.Length);
            var request = new AnalyzeMatchRequestContract
            {
                History = history.Data!,
                Format = history.Format,
                MatchLength = GetMatchLength(history.Type),
                GameIds = missingGameIds,
            };
            var result = await _analysisClient.AnalyzeMatchAsync(request, _stopping);
            var returnedGameIds = result.Games.Select(game => game.GameId).ToHashSet();
            var isComplete = result.MatchId == history.MatchId && result.Games.Length == missingGameIds.Length
                && returnedGameIds.SetEquals(missingGameIds)
                && result.Games.All(game => MatchesHistory(match.Games.Single(round => round.Id == game.GameId), game));
            if (!isComplete)
            {
                throw new AnalysisUnavailableException("The analysis service did not return the requested games.", UnavailableRetryAfter);
            }

            foreach (var game in result.Games)
            {
                games.Add(game.GameId, game);
                await _cache.SetGameAsync(history.MatchId, game.GameId, version, game, _stopping);
            }
        }

        var orderedGames = match.Games.Select(game => games[game.Id]).ToArray();
        var analysis = MatchAnalysisPayload.FromGames(history.MatchId, orderedGames);
        analysis.White.Points = match.PointCount(match.Player1Id);
        analysis.Black.Points = match.PointCount(match.Player2Id);
        return analysis;
    }

    private static bool MatchesHistory(IParsedGameHistory game, GameAnalysisPayload analysis)
    {
        var whitePoints = game.Winner == game.Player1Id ? game.Points : 0;
        var blackPoints = game.Winner == game.Player2Id ? game.Points : 0;
        return analysis.GameId == game.Id && analysis.Modus == game.Modus
            && analysis.White.PlayerId == game.Player1Id && analysis.White.Points == whitePoints
            && analysis.Black.PlayerId == game.Player2Id && analysis.Black.Points == blackPoints;
    }

    private static IParsedMatchHistory ParseHistory(MatchHistoryResponseContract history)
    {
        if (history.Format != HistoryFormat.MAT || string.IsNullOrEmpty(history.Data))
        {
            throw new InvalidDataException("The match has no MAT history to analyse.");
        }

        IParsedMatchHistory match;
        try
        {
            var parser = new MATParser();
            var text = parser.DecodeBinary(Convert.FromBase64String(history.Data));
            match = parser.ParseMatch(text);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException("The stored MAT history could not be parsed.", exception);
        }

        var validGames = match.Games.All(game => game.Id != Guid.Empty && game.Modus != GameModus.Unknown
            && game.Player1Id == match.Player1Id && game.Player2Id == match.Player2Id);
        var gameCount = match.Games.Count;
        var validMatch = match.Id == history.MatchId && match.Player1Id != Guid.Empty && match.Player2Id != Guid.Empty
            && gameCount > 0 && match.Games.Select(game => game.Id).Distinct().Count() == gameCount;
        if (!validMatch || !validGames)
        {
            throw new InvalidDataException("The stored MAT history has invalid match, game or player IDs.");
        }

        return match;
    }

    private void RemoveExpiredRuns()
    {
        var now = _clock.GetUtcNow();
        foreach (var (key, run) in _runs)
        {
            // the completion time is written before the run completes, so it is valid once the run is completed
            var isExpired = run.Completion.IsCompleted && run.CompletedAt + CompletedRetention <= now;
            if (isExpired)
            {
                _runs.TryRemove(KeyValuePair.Create(key, run));
            }
        }
    }

    internal static int? GetMatchLength(MatchType type)
    {
        // a cash game is analysed as money play
        return type switch
        {
            MatchType.FivePointGame => 5,
            MatchType.SevenPointGame => 7,
            _ => null
        };
    }

    private sealed class AnalysisRun
    {
        private readonly TaskCompletionSource<MatchAnalysisPayload> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<MatchAnalysisPayload> Completion => _completion.Task;

        public DateTimeOffset CompletedAt { get; private set; }

        public void Complete(MatchAnalysisPayload analysis, DateTimeOffset now)
        {
            CompletedAt = now;
            _completion.TrySetResult(analysis);
        }

        public void Fail(Exception exception, DateTimeOffset now)
        {
            CompletedAt = now;
            _completion.TrySetException(exception);
        }
    }
}

/// <summary>
/// Describes the states of an on-demand match analysis.
/// </summary>
public enum MatchAnalysisState
{
    /// <summary>
    /// The analysis is available.
    /// </summary>
    Ready,

    /// <summary>
    /// The analysis is running.
    /// </summary>
    Pending,

    /// <summary>
    /// The stored history cannot be analysed.
    /// </summary>
    Invalid,

    /// <summary>
    /// The analysis failed for a transient reason; asking again later can succeed.
    /// </summary>
    Unavailable
}

/// <summary>
/// Represents the answer of <see cref="MatchAnalysisService.GetMatchAsync"/>.
/// </summary>
/// <param name="State">The state of the analysis.</param>
/// <param name="Analysis">The analysis of both players if <paramref name="State"/> is <see cref="MatchAnalysisState.Ready"/>.</param>
/// <param name="Version">The analysis version if <paramref name="State"/> is <see cref="MatchAnalysisState.Ready"/>.</param>
/// <param name="RetryAfter">How long to wait before asking again if the analysis is pending or unavailable.</param>
/// <param name="Error">Why the history cannot be analysed if <paramref name="State"/> is <see cref="MatchAnalysisState.Invalid"/>.</param>
public sealed record MatchAnalysisLookup(
    MatchAnalysisState State,
    MatchAnalysisPayload? Analysis = null,
    string? Version = null,
    TimeSpan? RetryAfter = null,
    string? Error = null)
{
    /// <summary>
    /// Creates the answer of an available analysis.
    /// </summary>
    /// <param name="analysis">The analysis of both players.</param>
    /// <param name="version">The analysis version.</param>
    /// <returns>A <see cref="MatchAnalysisState.Ready"/> answer.</returns>
    public static MatchAnalysisLookup Ready(MatchAnalysisPayload analysis, string version)
    {
        return new(MatchAnalysisState.Ready, analysis, version);
    }

    /// <summary>
    /// Creates the answer of a running analysis.
    /// </summary>
    /// <param name="retryAfter">How long to wait before asking again.</param>
    /// <returns>A <see cref="MatchAnalysisState.Pending"/> answer.</returns>
    public static MatchAnalysisLookup Pending(TimeSpan retryAfter)
    {
        return new(MatchAnalysisState.Pending, RetryAfter: retryAfter);
    }

    /// <summary>
    /// Creates the answer of a history that cannot be analysed.
    /// </summary>
    /// <param name="error">Why the history cannot be analysed.</param>
    /// <returns>An <see cref="MatchAnalysisState.Invalid"/> answer.</returns>
    public static MatchAnalysisLookup Invalid(string error)
    {
        return new(MatchAnalysisState.Invalid, Error: error);
    }

    /// <summary>
    /// Creates the answer of a transient failure.
    /// </summary>
    /// <param name="retryAfter">How long to wait before asking again.</param>
    /// <returns>An <see cref="MatchAnalysisState.Unavailable"/> answer.</returns>
    public static MatchAnalysisLookup Unavailable(TimeSpan retryAfter)
    {
        return new(MatchAnalysisState.Unavailable, RetryAfter: retryAfter);
    }
}
