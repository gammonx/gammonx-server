# Implementation plan: evaluation batching

Goal: lower the CPU time per bot decision without changing the evaluation
quality. Every change keeps the same feature rows, the same search and the
same move selection. Only how rows are grouped into forward passes changes.

## Constraints

- **Production container: 0.25 vCPU, 500 MB RAM.** Inference is CPU bound and
  throttled by the CPU quota, so wall time is roughly CPU time / 0.25. Every
  CPU millisecond saved shortens the response by about 4 ms. Extra threads
  cannot add capacity; they only reach the quota sooner.
- **Quality gate (every phase).** For each fixture and bot level, every
  candidate equity stays within 1e-5 of the baseline and the selected move is
  identical. ONNX Runtime may pick different matrix kernels for different
  batch sizes, so results are not guaranteed to be bit-identical; 1e-5 is the
  tolerance the converter and the parity tests already use.
- **No move pruning** and no other change to the search.
- **Memory.** Five models stay loaded. Batch buffers grow by at most a few
  hundred KB; each phase checks the `MEMORY` lines of the harness.

## Current state (reference numbers)

From [performance-inference-runtime.md](../performance-inference-runtime.md),
ONNX Runtime, one intra-op thread, development laptop:

| Board | Candidates | 2-ply rows | Forward passes | Rows per pass | ms per pass | 1-ply wall ms |
|---|---:|---:|---:|---:|---:|---:|
| 1 | 131 | 104,291 | 3,305 | 31.6 | 1.513 | 26.3 |
| 2 | 53 | 28,008 | 904 | 31.0 | 1.804 | 8.5 |
| 3 | 96 | 61,717 | 1,981 | 31.2 | 1.603 | 9.6 |

- The forward pass is 86–87 % of a 2-ply evaluation.
- Easy, Medium and Hard all search at 1-ply
  (`BotLevel.ToSearchDepth`). Today the 1-ply path calls single-row
  `PredictAsync` once per candidate: 131 forward passes on board 1.
- The 2-ply search caps each request at `Math.Min(MaxBatchSize, 32)` rows
  (`BaseFeatureEvalServiceImpl.CalculateTwoPlyEquityAsync`). The worker limit
  is `maxInferenceBatchSize = 32` in `GammonX.Mars.Server/Program.cs`.
- Net architecture B (Backgammon, Tavla, Portes): 216→384→192→96→5, about
  176k multiply-adds per row. A 32-row pass at 1.51 ms is about 7 GFLOP/s,
  which is low for one core. Larger batches may therefore be noticeably
  cheaper per row. Phase 3 measures this.

## Phase 1: batch the 1-ply evaluation

### 1.1 Baseline first (before any code change)

The 1-ply samples are a few milliseconds long and the harness takes only
three samples (`MeasurementIterations = 3`), so the current numbers vary by up
to 2× between processes.

- Harness: add `--iterations N` to `nn eval` (default 3; replaces the
  constant for that command). Document it in the harness README.
- On the unchanged code, record per board 1–3: `nn eval --board B --level Hard
  --backend onnx --iterations 50`, 3 processes per board, alternating board
  order. Keep the console output (results directory under `out/performance/`).
- Also record `--level Expert` once per board as the 2-ply baseline for phase 4.

### 1.2 Implementation

In `BaseFeatureEvalServiceImpl.GetCandidatesByEvalAsync`, use a batched
1-ply path when a neural service is present and the search depth is 1-ply:

1. For each candidate (in order): apply its moves, compute the eval model (it
   is still returned in `FinalEvalResultModel.EvalModel`) and check for a
   terminal position.
   - Terminal: record the exact terminal result. No row is sent.
   - Otherwise: extract the features into the next buffer slot
     (`ExtractFeatures(..., destination)`) and remember the candidate index.
2. Undo the moves before the next candidate. The board is never mutated
   while a batch is awaited.
3. When the buffer holds as many rows as the request cap allows, await
   `PredictBatchAsync`, map each prediction back with `ToEvalResult` and reuse
   the buffers only after the batch completes. This is the same ownership rule
   as the 2-ply buffers.
4. Flush the remainder, then sort as today (stable, descending equity).

Unchanged:
- Without a neural service (training's linear score) the existing path stays.
- `EvalBoardStateAsync` and `EvalCubeAsync` evaluate one position; they stay
  single-row.
- Easy/Medium random selection works on the same sorted list.

Shared cap: replace the magic `32` with one internal constant or property,
the per-request row cap. Both the 1-ply and the 2-ply path use it, so phase 4
changes it in one place.

Expected effect: board 1 needs 5 passes instead of 131. Each row then goes
through the batch path, including the
`GameOutcomeModel.ToCanonical` conversion, exactly like a single-row request.
Equity is computed by the same `ToEvalResult`.

### 1.3 Tests

- `DefaultFeatureEvalServiceTests` (and the Fevga/Plakoto variants) mock
  `PredictAsync` for Hard. Change those mocks to `ExtractFeatures` plus
  `PredictBatchAsync`, keeping the asserted results.
- `BatchEvaluationTests`, new cases:
  - 1-ply batched equities match an independent single-row reference
    (`PredictAsync` per candidate) for every modus, within 1e-5.
  - Number of batches equals ceil(non-terminal candidates / cap); a terminal
    candidate in the middle submits no row and keeps its exact equity.
  - Rows are mapped back to the right candidate across batch boundaries.
- `SearchCancellationTests` already covers Hard; extend it with a failure
  during the second batch. The root board and history must be restored.
- `FeatureBufferTests`: 1-ply buffers are reused only after a completed batch.
- Run `GammonX.Mars.NN.Tests`, `GammonX.Mars.NN.TorchSharp.Tests`,
  `GammonX.Mars.NN.Onnx.Tests`, `GammonX.Mars.Server.Tests` and
  `GammonX.Mars.Training.Tests`, because training uses the same service.

## Phase 2: measure the 1-ply improvement

- Repeat exactly the 1.1 Hard runs on the new code (same iterations, process
  count and order).
- Quality gate: compare candidate scores and the selected move with the
  baseline. `nn eval` prints the selected move; for the per-candidate check
  use `nn cpu-case` (`TUNING_CANDIDATE` lines) with `GAMMONX_PERF_BOARD`,
  or add a Hard variant of it if needed.
- Report median and p95 wall time, CPU time, allocations and forward passes
  per board, before and after.
- Run the 2-ply Expert evaluation once per board to confirm it is unchanged.

## Phase 3: batch-size and thread sweep, input reuse

### 3.1 Forward-pass sweep (harness only)

The existing `nn cpu-case` and `cpu-tuning` cannot measure batches larger
than 32, because of the per-request cap. Add a harness-only command
`nn forward-sweep [--backend onnx|torchsharp]`:

- Capture real feature rows once from a board 1 2-ply search, for example
  through the counting service, 4,096 rows.
- For each batch size in {1, 8, 16, 32, 48, 64, 96, 128, 192, 256}, call
  `INetInferenceBackend.Run` directly on those rows: warm up, then measure
  enough passes for at least 2 s per size.
- Report µs per pass, µs per row, allocated bytes and the output checksum.
  Check that each row's output matches the batch-1 output within 1e-5.
- Run with `OMP_NUM_THREADS=1` and `=2`, 3 processes each, alternating order.

### 3.2 End-to-end sweep

- `nn cpu-case` with `GAMMONX_PERF_BATCH_SIZE` = 8, 16 and 32 (sizes the cap
  allows), boards 1–3, one thread. This confirms that 32 is the best size
  within the current cap.
- Threads: 1 vs 2 at batch 32. The quota makes more than one thread pointless
  in production, so this only documents the effect.

### 3.3 Production-like confirmation

Repeat the decisive sizes of 3.1 (32 and the best larger size) under the
production limits:

```powershell
dotnet publish src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release -r linux-x64 --self-contained false -o out/perf-linux
docker run --rm --cpus=0.25 --memory=500m -e OMP_NUM_THREADS=1 -v ${PWD}/out/perf-linux:/app mcr.microsoft.com/dotnet/runtime:10.0 dotnet /app/GammonX.Server.Performance.dll nn forward-sweep --backend onnx
```

Check first that the harness starts in the runtime image (TorchSharp native
dependencies). If it doesn't, use the SDK image or skip TorchSharp. Under the
quota, also compare the single-row latency of phase 4.3.

### 3.4 Input reuse

- `nn input-reuse --board B --backend onnx` for boards 1–3. It reports
  duplicate feature rows within each root candidate (within a batch, across
  batches and across rolls).
- Optional harness change: also measure duplicates across root candidates
  (do not reset the observer between candidates). Cross-candidate batching
  in phase 4 would make that sharing possible.
- Record only. A per-search result cache keeps the quality (identical rows
  produce identical outputs), but it is a separate decision. It is only worth
  a follow-up if the duplicate share exceeds about 10 %.

### 3.5 Decision gate for phase 4

Continue with phase 4 only if both hold:

- the forward cost per row at the best larger batch size is at least 10 %
  lower than at 32, in the laptop runs and under the 0.25 vCPU limit;
- the ranking of sizes is stable across the 3 processes.

Otherwise stop: record the results and keep 32. Cross-candidate batching at
32 alone saves only 1.4–3.2 % of the passes (fuller last batches) and is not
pursued, as decided.

Record phase 2 and 3 results in a new `docs/performance-eval-batching.md`
(environment, commands, tables, caveats, as in the runtime baseline), and link
it from `AGENTS.md` and the harness README.

## Phase 4: larger batches across candidates (only if 3.5 passes)

### 4.1 Batch size and fairness design

There is one worker per modus, it is FIFO, and it combines whole requests up
to `MaxBatchSize` rows. A 2-ply search keeps at most one request in the queue,
because it awaits each batch. So a single-row request (cube, board eval) or a
1-ply request waits at most for:

- the pass that is running, plus
- one queued request per concurrent search.

Larger batches lengthen each pass. Under the CPU quota a long pass can also
span a throttling pause.

Design:
- **Worker limit `W`** (Program.cs) and **request cap `C`** (phase 1
  constant), chosen from the sweep.
- **Headroom `W > C`**, for example `C = 96`, `W = 128`. The worker can then add
  queued single-row and small 1-ply requests to a full search request in the
  same pass, instead of making them wait for the next one. The worker already
  takes requests in FIFO order while they fit.
- Fix the outdated comment in `Program.cs`; it points to a test folder that no
  longer exists.

### 4.2 Cross-candidate streaming in the 2-ply search

Stream rows across root candidates instead of flushing at each candidate's
end. Only one batch of `C` rows is ever in flight, so it batches more
candidates together without holding all of them:

- `TwoPlySearchEvaluator` takes the root board and the candidate list and
  iterates candidates in order:
  - apply the root moves;
  - terminal root position: exact result, no rows;
  - otherwise enumerate the 21 rolls and their replies on the working board as
    today, and tag each prepared row with (candidate, roll);
  - undo the root moves before moving to the next candidate.
- Extracted features are copied into the request buffer, so no board needs to
  outlive its candidate. The state per candidate is its 21 best-reply results.
- Flush whenever `C` rows are pending, plus once at the end. Score
  attribution uses the tags; averaging per candidate is unchanged
  (`AverageBestReplies`).
- Same restoration guarantees as today. The root board is restored on
  failure and cancellation, and the board is never mutated during an await.
- 1-ply keeps its phase 1 path with the new `C`.

### 4.3 Measurements

- Quality gate on boards 1–3 and the `compare-backends` fixtures at
  Expert and Hard.
- `nn eval` / `nn profile` at Expert: wall time, CPU time, forward passes,
  rows per pass, allocations and memory. Compare with the phase 1.1 Expert
  baseline. Accept only a repeatable gain of at least 5 % (2 of 3 rounds per
  board).
- **Fairness gate.** Extend `nn inference`, which today runs two concurrent
  Expert searches plus single-row probes, with a Hard (1-ply) probe. Compare
  `C`/`W` with the current 32/32:
  - single-row p95 at most +10 % (or +0.1 ms) and worst case at most +25 % (or
    +0.5 ms);
  - mixed throughput at least 97 % of the baseline.
  
  These are the thresholds of the earlier candidate-window study; adjust them
  if production needs differ. Repeat the decisive comparison under
  `--cpus=0.25 --memory=500m`.

### 4.4 Tests

- `TwoPlySearchEvaluatorTests` / `BatchEvaluationTests`:
  - streamed equities equal the independent per-candidate reference within
    1e-5;
  - rows that straddle a candidate boundary are attributed to the right
    candidate and roll;
  - a terminal candidate in the middle sends no rows;
  - every batch except the last is full;
  - failure and cancellation restore the root board.
- `BatchedNeuralEvalServiceTests`: a single-row request queued behind a full
  `C`-row request runs in the same pass when `W - C` leaves room.
- `FeatureBufferTests`: buffers are reused only after completed batches
  across candidate boundaries.

### 4.5 Documentation

Update `docs/performance-eval-batching.md` with the phase 4 results, the
harness README (new commands and options), the Program.cs comment and
`CHANGELOG.md`.

## Open decisions

- Exact fairness thresholds for 4.3, given real production traffic (how many
  concurrent Expert searches per container).
- Headroom `W - C`, depending on the sweep (a fixed 32 rows, or a ratio).
- Whether the container run in 3.3 is feasible as described, or needs an SDK
  image.
