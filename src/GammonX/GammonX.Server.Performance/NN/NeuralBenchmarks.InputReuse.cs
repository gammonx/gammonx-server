using GammonX.Engine.Extensions;
using GammonX.Mars.NN;
using GammonX.Engine.Models;
using GammonX.Engine.Services;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Services;
using GammonX.Mars.NN.Tests.Data;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{

    public async Task MeasureIdenticalInputs(int boardNumber)
    {
        var json = boardNumber switch
        {
            1 => MockBoards.PerformanceBoard1,
            2 => MockBoards.PerformanceBoard2,
            3 => MockBoards.PerformanceBoard3,
            _ => throw new ArgumentOutOfRangeException(nameof(boardNumber))
        };
        var contract = JsonConvert.DeserializeObject<BoardModelContract>(json);
        Assert.NotNull(contract);
        var boardService = BoardServiceFactory.Create(GameModus.Backgammon);
        var board = boardService.CreateBoard(contract);
        int[] rolls = boardNumber == 2 ? [3, 2] : [2, 2, 2, 2];
        var moves = boardService.GetUniqueLegalMoveSequences(board, false, rolls, cancellationToken);
        using var neural = backend.CreateService(GameModus.Backgammon);
        await neural.StartAsync(cancellationToken);
        output.WriteLine(backend.Describe());
        try
        {
            var observer = new DuplicateInputObserver(neural);
            var service = Assert.IsAssignableFrom<BaseFeatureEvalServiceImpl>(FeatureEvalServiceFactory.Create(GameModus.Backgammon, observer));
            output.WriteLine("DUPLICATES columns: board,root,logical_rows,unique_rows,within_batch_duplicates,cross_batch_duplicates,groups,groups_with_new_rows,unique_payload_bytes,cross_roll_duplicates,cross_candidate_duplicates,pass_rows,skipped_repeats");
            for (var index = 0; index < moves.Length; index++)
            {
                var (groups, skippedRepeats) = ExpectedReplyGroups(boardService, board, moves[index]);
                observer.Reset(groups);
                var result = await service.EvalMoveSequenceAsync(new FeatureEvalOptions
                {
                    BoardContract = contract,
                    IsWhite = false,
                    Candidate = moves[index],
                    BotLevel = BotLevel.Expert,
                    ContactWeights = EvalWeights.DefaultContactWeights,
                    TurnNumber = 0,
                }, cancellationToken);
                Assert.True(double.IsFinite(result.Equity));
                Assert.Equal(observer.Rows, observer.Unique + observer.WithinBatchDuplicates + observer.CrossBatchDuplicates);
                Assert.Equal(0, observer.RemainingGroups);
                output.WriteLine(FormattableString.Invariant(
                    $"DUPLICATES,Board{boardNumber},{index + 1},{observer.Rows},{observer.Unique},{observer.WithinBatchDuplicates},{observer.CrossBatchDuplicates},{observer.Groups},{observer.GroupsWithNewRows},{observer.PayloadBytes},{observer.CrossRollDuplicates},{observer.CrossCandidateDuplicates},{CountPassRows(boardService, board, moves[index])},{skippedRepeats}"));
            }

            // a cache shared by all root candidates needs one exact key per unique row of the search
            var lookupMicroseconds = observer.MeasureSearchLookupMicroseconds();
            output.WriteLine("SEARCH columns: board,root_candidates,search_unique_rows,unique_key_bytes,lookup_us_per_row");
            output.WriteLine(FormattableString.Invariant(
                $"SEARCH,Board{boardNumber},{moves.Length},{observer.SearchUnique},{observer.SearchUnique * (long)observer.FeatureCount * sizeof(float)},{lookupMicroseconds:F4}"));
        }
        finally
        {
            await neural.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Counts the opponent rolls without a legal move after the candidate; each of them scores the same pass position.
    /// </summary>
    private int CountPassRows(IBoardService service, IBoardModel initial, MoveSequenceModel move)
    {
        var root = initial.DeepClone();
        foreach (var step in move.Moves)
        {
            service.MoveCheckerTo(root, step.From, step.To, false);
        }

        var passes = 0;
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++)
            {
                int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                if (service.GetUniqueLegalMoveSequences(root, true, rolls, cancellationToken).Length == 0)
                {
                    passes++;
                }
            }
        }

        return passes;
    }

    /// <summary>
    /// Predicts the inference groups of one candidate: the search sends each distinct reply position once, at its first
    /// occurrence, so repeated positions of later rolls are counted as skipped repeats instead of rows.
    /// </summary>
    private (List<int[]> Groups, int SkippedRepeats) ExpectedReplyGroups(
        IBoardService service, IBoardModel initial, MoveSequenceModel move)
    {
        var root = initial.DeepClone();
        foreach (var step in move.Moves)
        {
            service.MoveCheckerTo(root, step.From, step.To, false);
        }

        var groups = new List<int[]>();
        var pending = new List<int>(BaseFeatureEvalServiceImpl.MaxRequestBatchSize);
        var seenPositions = new HashSet<string>();
        var skippedRepeats = 0;
        for (var die1 = 1; die1 <= 6; die1++)
        {
            for (var die2 = die1; die2 <= 6; die2++)
            {
                int[] rolls = die1 == die2 ? [die1, die1, die1, die1] : [die1, die2];
                var sequences = service.GetUniqueLegalMoveSequences(root, true, rolls, cancellationToken);
                var replies = sequences.Length == 0
                    ? [root]
                    : sequences.Select(sequence => ApplyReply(service, root, sequence));
                foreach (var reply in replies)
                {
                    var newPosition = seenPositions.Add(JsonConvert.SerializeObject(reply.ToContract(false)));
                    if (!newPosition)
                    {
                        skippedRepeats++;
                        continue;
                    }

                    pending.Add(die1 * 10 + die2);
                    if (pending.Count == BaseFeatureEvalServiceImpl.MaxRequestBatchSize)
                    {
                        groups.Add(pending.ToArray());
                        pending.Clear();
                    }
                }
            }
        }

        if (pending.Count > 0)
        {
            groups.Add(pending.ToArray());
        }

        return (groups, skippedRepeats);
    }

    private static IBoardModel ApplyReply(IBoardService service, IBoardModel root, MoveSequenceModel sequence)
    {
        var reply = root.DeepClone();
        foreach (var step in sequence.Moves)
        {
            service.MoveCheckerTo(reply, step.From, step.To, true);
        }

        return reply;
    }

    private sealed class DuplicateInputObserver(INeuralEvalService inner) : INeuralEvalService
    {
        private readonly Dictionary<float[], int> _seen = new(NeuralInputComparer.Instance);
        // the rows of all root candidates evaluated so far; never reset between candidates
        private readonly HashSet<float[]> _searchSeen = new(NeuralInputComparer.Instance);
        private Queue<int[]> _groups = new();
        public int Rows { get; private set; }
        public int Unique => _seen.Count;
        public int SearchUnique => _searchSeen.Count;
        public int CrossCandidateDuplicates { get; private set; }
        public int FeatureCount { get; private set; }
        public int WithinBatchDuplicates { get; private set; }
        public int CrossBatchDuplicates { get; private set; }
        public int CrossRollDuplicates { get; private set; }
        public int Groups { get; private set; }
        public int GroupsWithNewRows { get; private set; }
        public long PayloadBytes { get; private set; }
        public int MaxBatchSize => inner.MaxBatchSize;
        public int RemainingGroups => _groups.Count;

        public void Reset(IEnumerable<int[]> groups)
        {
            _seen.Clear();
            _groups = new Queue<int[]>(groups);
            Rows = WithinBatchDuplicates = CrossBatchDuplicates = Groups = GroupsWithNewRows = 0;
            CrossRollDuplicates = 0;
            CrossCandidateDuplicates = 0;
            PayloadBytes = 0;
        }

        /// <summary>
        /// Measures one exact-key lookup per unique search row, three times, as the cost of a cache hit check.
        /// </summary>
        /// <returns>The mean lookup time in microseconds per row.</returns>
        public double MeasureSearchLookupMicroseconds()
        {
            var keys = _searchSeen.Select(row => row.ToArray()).ToArray();
            var hits = 0;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var round = 0; round < 3; round++)
            {
                foreach (var key in keys)
                {
                    if (_searchSeen.Contains(key))
                    {
                        hits++;
                    }
                }
            }

            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            Assert.Equal(3 * keys.Length, hits);
            return elapsed.TotalMicroseconds / (3d * keys.Length);
        }

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite) =>
            inner.ExtractFeatures(model, board, isWhite);

        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination) =>
            inner.ExtractFeatures(model, board, isWhite, destination);

        public Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken) =>
            inner.PredictAsync(model, board, isWhite, cancellationToken);

        public Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            var group = _groups.Dequeue();
            Assert.Equal(group.Length, features.Length);
            var batch = new HashSet<float[]>(NeuralInputComparer.Instance);
            var misses = 0;
            Groups++;
            for (var index = 0; index < features.Length; index++)
            {
                var row = features[index];
                var roll = group[index];
                Rows++;
                if (!batch.Add(row))
                {
                    WithinBatchDuplicates++;
                    if (_seen[row] != roll)
                        CrossRollDuplicates++;
                    continue;
                }
                if (!_seen.TryGetValue(row, out var firstRoll))
                {
                    // Keep stable keys after the caller reuses its feature buffers.
                    var key = row.ToArray();
                    _seen.Add(key, roll);
                    FeatureCount = key.Length;
                    // a row that is new for its candidate may repeat a row of an earlier candidate
                    if (!_searchSeen.Add(key))
                    {
                        CrossCandidateDuplicates++;
                    }
                    misses++;
                    PayloadBytes += row.Length * sizeof(float);
                }
                else
                {
                    CrossBatchDuplicates++;
                    if (firstRoll != roll)
                        CrossRollDuplicates++;
                }
            }
            if (misses > 0)
                GroupsWithNewRows++;
            return inner.PredictBatchAsync(features, cancellationToken);
        }
    }
}
