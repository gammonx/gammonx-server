using GammonX.Engine.Extensions;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN;
using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private static readonly int[][] OpeningRolls = [[1, 2], [6, 5], [3, 1], [1, 1], [4, 4], [6, 6]];
    private static readonly BotLevel[] ComparedLevels = [BotLevel.Hard, BotLevel.Expert];

    /// <summary>
    /// Evaluates the same positions with TorchSharp and ONNX Runtime and reports output differences and decision agreement.
    /// </summary>
    /// <remarks>
    /// Every TorchSharp batch is also sent to ONNX Runtime, so the output difference covers the real feature rows of the search.
    /// The equity difference and the selected move come from two independent evaluations, one per runtime.
    /// </remarks>
    public async Task CompareBackends()
    {
        var torchSharp = backend.With(NeuralBackendKind.TorchSharp);
        var onnx = backend.With(NeuralBackendKind.Onnx);
        output.WriteLine(torchSharp.Describe());
        output.WriteLine(onnx.Describe());
        output.WriteLine("COMPARE columns: modus,position,rolls,level,candidates,rows,max_output_diff,max_equity_diff,top_gap,same_move,torchsharp_move,onnx_move");

        var results = new List<BackendComparison>();
        foreach (var modusFixtures in CreateComparisonFixtures().GroupBy(fixture => fixture.Modus))
        {
            using var torchSharpService = torchSharp.CreateService(modusFixtures.Key);
            using var onnxService = onnx.CreateService(modusFixtures.Key);
            await torchSharpService.StartAsync(cancellationToken);
            await onnxService.StartAsync(cancellationToken);
            try
            {
                foreach (var fixture in modusFixtures)
                {
                    foreach (var level in ComparedLevels)
                    {
                        var comparison = await CompareAsync(fixture, level, torchSharpService, onnxService);
                        results.Add(comparison);
                        output.WriteLine(FormattableString.Invariant(
                            $"COMPARE,{fixture.Modus},{fixture.Name},{string.Join('-', fixture.Rolls)},{level},{comparison.Candidates},{comparison.Rows},{comparison.MaxOutputDifference:E3},{comparison.MaxEquityDifference:E3},{comparison.TopGap:E3},{comparison.SameMove},{comparison.TorchSharpMove},{comparison.OnnxMove}"));
                    }
                }
            }
            finally
            {
                await onnxService.StopAsync(CancellationToken.None);
                await torchSharpService.StopAsync(CancellationToken.None);
            }
        }

        var disagreements = results.Where(result => !result.SameMove).ToArray();
        var smallestDisagreementGap = disagreements.Length == 0 ? double.NaN : disagreements.Min(result => result.TopGap);
        output.WriteLine("COMPARE_SUMMARY columns: comparisons,same_move,rows,max_output_diff,max_equity_diff,smallest_disagreement_top_gap");
        output.WriteLine(FormattableString.Invariant(
            $"COMPARE_SUMMARY,{results.Count},{results.Count - disagreements.Length},{results.Sum(result => result.Rows)},{results.Max(result => result.MaxOutputDifference):E3},{results.Max(result => result.MaxEquityDifference):E3},{smallestDisagreementGap:E3}"));
    }

    private async Task<BackendComparison> CompareAsync(
        ComparisonFixture fixture,
        BotLevel level,
        BatchedNeuralEvalService torchSharpService,
        BatchedNeuralEvalService onnxService)
    {
        var comparing = new ComparingNeuralEvalService(torchSharpService, onnxService);
        var torchSharpScores = await FeatureEvalServiceFactory.Create(fixture.Modus, comparing)
            .EvalMoveSequencesForTrainingAsync(CreateComparisonOptions(fixture, level), cancellationToken);
        var onnxScores = await FeatureEvalServiceFactory.Create(fixture.Modus, onnxService)
            .EvalMoveSequencesForTrainingAsync(CreateComparisonOptions(fixture, level), cancellationToken);

        var onnxEquities = onnxScores.ToDictionary(score => MoveKey(score.MoveSequence), score => score.Equity);
        var sameCandidates = torchSharpScores.Count == onnxScores.Count
            && torchSharpScores.All(score => onnxEquities.ContainsKey(MoveKey(score.MoveSequence)));
        Assert.True(sameCandidates, $"Both runtimes must score the same candidates for {fixture.Modus} {fixture.Name}.");

        var maxEquityDifference = torchSharpScores.Count == 0
            ? 0
            : torchSharpScores.Max(score => Math.Abs(score.Equity - onnxEquities[MoveKey(score.MoveSequence)]));
        // the results are ordered best first; a small gap marks a near-tie that may flip between runtimes
        var topGap = torchSharpScores.Count > 1 ? torchSharpScores[0].Equity - torchSharpScores[1].Equity : double.NaN;
        var torchSharpMove = MoveKey(torchSharpScores.Select(level));
        var onnxMove = MoveKey(onnxScores.Select(level));

        return new BackendComparison(
            torchSharpScores.Count,
            comparing.Rows,
            comparing.MaxOutputDifference,
            maxEquityDifference,
            topGap,
            torchSharpMove == onnxMove,
            torchSharpMove,
            onnxMove);
    }

    private static FeatureEvalOptions CreateComparisonOptions(ComparisonFixture fixture, BotLevel level)
    {
        // board construction owns the contract's arrays, so every evaluation gets its own contract
        var request = new EvalMoveRequestContract
        {
            TurnNumber = 0,
            Board = fixture.CreateContract(),
            BotLevel = level,
            IsWhite = fixture.IsWhite,
            Modus = fixture.Modus,
            Rolls = fixture.Rolls
        };
        return new FeatureEvalOptions
        {
            EvalMoveRequest = request,
            ContactWeights = EvalWeights.GetContactWeights(fixture.Modus),
            TurnNumber = request.TurnNumber
        };
    }

    private static IEnumerable<ComparisonFixture> CreateComparisonFixtures()
    {
        foreach (var board in new[] { 1, 2, 3 })
        {
            var json = GetBoardJson(board);
            yield return new ComparisonFixture(
                GameModus.Backgammon,
                $"Board{board}",
                CreateRolls(board == 2 ? 3 : 2, 2),
                false,
                () => JsonConvert.DeserializeObject<BoardModelContract>(json)!);
        }

        foreach (var modus in new[] { GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Fevga, GameModus.Plakoto })
        {
            foreach (var roll in OpeningRolls)
            {
                yield return new ComparisonFixture(
                    modus,
                    "Opening",
                    CreateRolls(roll[0], roll[1]),
                    true,
                    () => BoardServiceFactory.Create(modus).CreateBoard().ToContract(false));
            }
        }
    }

    private sealed record ComparisonFixture(GameModus Modus, string Name, int[] Rolls, bool IsWhite, Func<BoardModelContract> CreateContract);

    private sealed record BackendComparison(
        int Candidates,
        long Rows,
        double MaxOutputDifference,
        double MaxEquityDifference,
        double TopGap,
        bool SameMove,
        string TorchSharpMove,
        string OnnxMove);

    /// <summary>
    /// Answers with the primary service and records how far the secondary service's outputs differ on the same rows.
    /// </summary>
    private sealed class ComparingNeuralEvalService(INeuralEvalService primary, INeuralEvalService secondary) : INeuralEvalService
    {
        private readonly Lock _gate = new();
        private long _rows;
        private double _maxOutputDifference;

        public long Rows => Interlocked.Read(ref _rows);

        public double MaxOutputDifference
        {
            get
            {
                lock (_gate)
                {
                    return _maxOutputDifference;
                }
            }
        }

        public int MaxBatchSize => primary.MaxBatchSize;

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite)
        {
            return primary.ExtractFeatures(model, board, isWhite);
        }

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination)
        {
            return primary.ExtractFeatures(model, board, isWhite, destination);
        }

        public async Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken)
        {
            var features = primary.ExtractFeatures(model, board, isWhite);
            var predictions = await PredictBatchAsync([features], cancellationToken);
            return predictions[0];
        }

        public async Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            // both calls complete before returning, so the caller's feature rows stay valid for the second runtime
            var expected = await primary.PredictBatchAsync(features, cancellationToken);
            var actual = await secondary.PredictBatchAsync(features, cancellationToken);
            var difference = expected.Zip(actual)
                .SelectMany(pair => pair.First.Zip(pair.Second, (left, right) => (double)Math.Abs(left - right)))
                .DefaultIfEmpty(0)
                .Max();

            Interlocked.Add(ref _rows, features.Length);
            lock (_gate)
            {
                _maxOutputDifference = Math.Max(_maxOutputDifference, difference);
            }

            return expected;
        }
    }
}
