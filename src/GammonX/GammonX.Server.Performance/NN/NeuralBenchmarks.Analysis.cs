using System.Diagnostics;
using System.Globalization;
using System.Text;

using GammonX.Engine.Analysis;
using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN;
using GammonX.Mars.NN.Analysis;
using GammonX.Mars.NN.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.History.MAT;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private const int AnalysisMatchLength = 7;
    private const int MaxSelfPlayTurns = 400;
    private const int MaxMatchGames = 20;
    private static readonly GameModus[] AnalysisModi = [GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Plakoto, GameModus.Fevga];

    /// <summary>
    /// Measures the analysis of whole games per game modus and reference depth.
    /// </summary>
    /// <remarks>
    /// Every game is a seeded 1-ply self-play of the real net, written as MAT and replayed like a stored history.
    /// One <c>ANALYSIS</c> line per game and depth reports the wall and CPU time of the analysis (luck included),
    /// the decision count and the size of the compressed history the analysis request carries.
    /// </remarks>
    /// <param name="games">The number of games per game modus.</param>
    /// <param name="parallelism">The number of decisions of one game analysed in parallel.</param>
    public async Task MeasureGameAnalysis(int games, int parallelism)
    {
        output.WriteLine(backend.Describe());
        output.WriteLine("ANALYSIS columns: modus,game,ply,parallelism,turns,decisions,counted,wall_ms,cpu_ms,history_base64_bytes");

        foreach (var modus in AnalysisModi)
        {
            using var neuralService = backend.CreateService(modus);
            await neuralService.StartAsync(CancellationToken.None);
            try
            {
                var evalService = FeatureEvalServiceFactory.Create(modus, neuralService);
                for (var game = 0; game < games; game++)
                {
                    var board = await PlaySelfPlayGameAsync(modus, evalService, seed: 4711 + game);
                    var mat = WriteGameMat(board, modus, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), winner: Guid.Empty, points: 0);
                    var compressedBytes = Convert.ToBase64String(new MATParser().EncodeBinary(mat)).Length;

                    foreach (var depth in new[] { SearchDepth.OnePly, SearchDepth.TwoPly })
                    {
                        await MeasureAnalysisAsync(modus, evalService, mat, game, depth, parallelism, compressedBytes);
                    }
                }
            }
            finally
            {
                await neuralService.StopAsync(CancellationToken.None);
            }
        }
    }

    private async Task MeasureAnalysisAsync(
        GameModus modus,
        IFeatureEvalService evalService,
        string mat,
        int game,
        SearchDepth depth,
        int parallelism,
        int compressedBytes)
    {
        var history = new MATParser().ParseGame(mat);
        var context = new GameReplayContext { MatchLength = AnalysisMatchLength, WhitePoints = 0, BlackPoints = 0 };
        var analyzer = new GameAnalyzer(_ => evalService, new AnalysisOptions
        {
            ReferenceDepth = depth,
            MaxDegreeOfParallelism = parallelism,
        });

        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var wall = Stopwatch.StartNew();

        var replay = new MatchReplayService().ReplayGame(history, context, cancellationToken);
        var analysis = await analyzer.AnalyzeAsync(replay, cancellationToken);

        wall.Stop();
        process.Refresh();
        var cpu = process.TotalProcessorTime - cpuBefore;

        var turns = replay.Decisions.OfType<CheckerDecisionRecord>().Count();
        var counted = analysis.Decisions.Count(decision => decision.IsCounted);
        var ply = depth == SearchDepth.TwoPly ? 2 : 1;
        output.WriteLine(FormattableString.Invariant(
            $"ANALYSIS,{modus},{game},{ply},{parallelism},{turns},{analysis.Decisions.Count},{counted},{wall.Elapsed.TotalMilliseconds:F0},{cpu.TotalMilliseconds:F0},{compressedBytes}"));
    }

    /// <summary>
    /// Measures the analysis of whole matches per variant and reference depth, like the match analysis endpoint.
    /// </summary>
    /// <remarks>
    /// Every match is a seeded 1-ply self-play until one player reaches the match length; Tavli rotates Portes,
    /// Plakoto and Fevga. The match is written as match MAT, replayed with the score of each game and analysed game
    /// by game. One <c>ANALYSIS_MATCH</c> line per match and depth reports the totals.
    /// </remarks>
    /// <param name="matchLength">The points needed to win the match.</param>
    /// <param name="parallelism">The number of decisions of one game analysed in parallel.</param>
    public async Task MeasureMatchAnalysis(int matchLength, int parallelism)
    {
        output.WriteLine(backend.Describe());
        output.WriteLine("ANALYSIS_MATCH columns: variant,ply,parallelism,match_length,games,turns,decisions,counted,wall_ms,cpu_ms,history_base64_bytes");

        (string Variant, GameModus[] Modi)[] variants =
        [
            ("Backgammon", [GameModus.Backgammon]),
            ("Tavla", [GameModus.Tavla]),
            ("Tavli", [GameModus.Portes, GameModus.Plakoto, GameModus.Fevga]),
        ];

        foreach (var (variant, modi) in variants)
        {
            var neuralServices = modi.ToDictionary(modus => modus, modus => backend.CreateService(modus));
            try
            {
                foreach (var neuralService in neuralServices.Values)
                {
                    await neuralService.StartAsync(CancellationToken.None);
                }

                var evalServices = neuralServices.ToDictionary(entry => entry.Key, entry => FeatureEvalServiceFactory.Create(entry.Key, entry.Value));
                var mat = await PlaySelfPlayMatchAsync(modi, evalServices, matchLength);
                var compressedBytes = Convert.ToBase64String(new MATParser().EncodeBinary(mat)).Length;

                foreach (var depth in new[] { SearchDepth.OnePly, SearchDepth.TwoPly })
                {
                    await MeasureMatchAnalysisAsync(variant, evalServices, mat, matchLength, depth, parallelism, compressedBytes);
                }
            }
            finally
            {
                foreach (var neuralService in neuralServices.Values)
                {
                    await neuralService.StopAsync(CancellationToken.None);
                    neuralService.Dispose();
                }
            }
        }
    }

    private async Task MeasureMatchAnalysisAsync(
        string variant,
        IReadOnlyDictionary<GameModus, IFeatureEvalService> evalServices,
        string mat,
        int matchLength,
        SearchDepth depth,
        int parallelism,
        int compressedBytes)
    {
        var history = new MATParser().ParseMatch(mat);
        var analyzer = new GameAnalyzer(modus => evalServices[modus], new AnalysisOptions
        {
            ReferenceDepth = depth,
            MaxDegreeOfParallelism = parallelism,
        });

        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var wall = Stopwatch.StartNew();

        // the endpoint analyses the games one after another, each in its own slot
        var replay = new MatchReplayService().ReplayMatch(history, matchLength, cancellationToken);
        var analyses = new List<GameAnalysis>(replay.Games.Count);
        foreach (var game in replay.Games)
        {
            analyses.Add(await analyzer.AnalyzeAsync(game, cancellationToken));
        }

        wall.Stop();
        process.Refresh();
        var cpu = process.TotalProcessorTime - cpuBefore;

        var turns = replay.Games.Sum(game => game.Decisions.OfType<CheckerDecisionRecord>().Count());
        var decisions = analyses.Sum(analysis => analysis.Decisions.Count);
        var counted = analyses.Sum(analysis => analysis.Decisions.Count(decision => decision.IsCounted));
        var ply = depth == SearchDepth.TwoPly ? 2 : 1;
        output.WriteLine(FormattableString.Invariant(
            $"ANALYSIS_MATCH,{variant},{ply},{parallelism},{matchLength},{replay.Games.Count},{turns},{decisions},{counted},{wall.Elapsed.TotalMilliseconds:F0},{cpu.TotalMilliseconds:F0},{compressedBytes}"));
    }

    private async Task<string> PlaySelfPlayMatchAsync(
        GameModus[] modi,
        IReadOnlyDictionary<GameModus, IFeatureEvalService> evalServices,
        int matchLength)
    {
        var whitePlayer = Guid.NewGuid();
        var blackPlayer = Guid.NewGuid();
        var whitePoints = 0;
        var blackPoints = 0;
        var games = new List<string>();

        while (whitePoints < matchLength && blackPoints < matchLength && games.Count < MaxMatchGames)
        {
            var modus = modi[games.Count % modi.Length];
            var board = await PlaySelfPlayGameAsync(modus, evalServices[modus], seed: 4711 + games.Count);

            // a game without a winner (a Plakoto draw or the turn limit) awards no points
            var whiteWon = board.BearOffCountWhite == board.WinConditionCount;
            var blackWon = board.BearOffCountBlack == board.WinConditionCount;
            var winner = whiteWon ? whitePlayer : blackWon ? blackPlayer : Guid.Empty;
            var points = winner == Guid.Empty ? 0 : board.ToGameResult(winner, whiteWon).Points;
            whitePoints += whiteWon ? points : 0;
            blackPoints += blackWon ? points : 0;

            games.Add(WriteGameMat(board, modus, Guid.NewGuid(), whitePlayer, blackPlayer, winner, points));
        }

        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Match '{Guid.NewGuid()}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Player 1 White Checkers '{whitePlayer}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Player 2 Black Checkers '{blackPlayer}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Length '{games.Count}']");
        foreach (var game in games)
        {
            builder.Append(game);
        }

        return builder.ToString();
    }

    private async Task<IBoardModel> PlaySelfPlayGameAsync(GameModus modus, IFeatureEvalService evalService, int seed)
    {
        var boardService = BoardServiceFactory.Create(modus);
        var board = boardService.CreateBoard();
        var random = new Random(seed);
        var isWhite = true;

        for (var turn = 0; turn < MaxSelfPlayTurns && !IsGameOver(board); turn++)
        {
            var die1 = random.Next(1, 7);
            var die2 = random.Next(1, 7);
            var rolls = die1 == die2 ? new[] { die1, die1, die1, die1 } : [die1, die2];
            boardService.AddRollEventToHistory(board, isWhite, rolls);

            var request = new EvalMoveRequestContract
            {
                Modus = modus,
                Board = CopyContract(board),
                Rolls = rolls,
                IsWhite = isWhite,
                BotLevel = BotLevel.Hard,
                TurnNumber = turn,
            };
            var move = await evalService.EvalMoveSequencesAsync(new FeatureEvalOptions
            {
                EvalMoveRequest = request,
                IsWhite = isWhite,
                TurnNumber = turn,
                ContactWeights = EvalWeights.GetContactWeights(modus),
            }, cancellationToken);

            foreach (var step in move.Moves)
            {
                boardService.MoveCheckerTo(board, step.From, step.To, isWhite);
            }

            isWhite = !isWhite;
        }

        return board;
    }

    private static string WriteGameMat(IBoardModel board, GameModus modus, Guid gameId, Guid whitePlayer, Guid blackPlayer, Guid winner, int points)
    {
        // the same header and event order as the game server's game history
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Game '{gameId}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Player 1 White Checkers '{whitePlayer}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Player 2 Black Checkers '{blackPlayer}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Game Modus '{modus}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Winner '{winner}']");
        builder.AppendLine(CultureInfo.InvariantCulture, $";[Points '{points}']");
        foreach (var historyEvent in board.History.Events.Reverse())
        {
            builder.AppendLine(historyEvent.ToString());
        }

        return builder.ToString();
    }

    private static BoardModelContract CopyContract(IBoardModel board)
    {
        // a contract shares the board's arrays, and the evaluation builds its own board from the contract
        var contract = board.ToContract(false);
        contract.Fields = contract.Fields.ToArray();
        contract.PinnedFields = contract.PinnedFields?.ToArray();
        return contract;
    }

    private static bool IsGameOver(IBoardModel board)
    {
        var bothMothersPinned = board is IPinModel { BothMothersArePinned: true };
        var bornOff = board.BearOffCountWhite == board.WinConditionCount || board.BearOffCountBlack == board.WinConditionCount;
        return bornOff || bothMothersPinned;
    }
}
