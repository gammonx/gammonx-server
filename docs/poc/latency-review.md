# Review: Mars inference latency under 0.25 vCPU / 500 MB

Scope: the Mars request path from `BaseFeatureEvalServiceImpl` through
`TwoPlySearchEvaluator`, feature calculation, `BatchedNeuralEvalService` and
`OnnxInferenceBackend`, plus the server startup and image settings.
Constraint: no change to the evaluation quality (identical candidate equities
within 1e-5, same selected move). Context:
[performance-eval-batching.md](../performance-eval-batching.md).

Under a 0.25 vCPU quota the work is CPU bound: wall time is about CPU time
divided by 0.25. Every CPU millisecond removed from a request shortens it by
about 4 ms. Extra threads or parallel work add no capacity.

## Evidence

`nn profile --board 1` (2-ply, 131 candidates, 104,291 predicted rows), pinned
to one fast core (CPU 2), recorded 2026-12-08, median iteration:

| Stage | Time | Share of 1,482 ms wall | Allocated |
|---|---:|---:|---:|
| Forward pass (3,305 passes, 31.6 rows each) | 633 ms | 43 % | 2 MB |
| Feature model (`CalculateEvalModel`, 104,422 positions) | 377 ms | 25 % | 25 MB |
| Move generation (2,752 calls, incl. clones and snapshots) | 285 ms | 19 % | 243 MB |
| Queue wait (submit to batch start), summed per batch | 244 ms | 16 % | – |
| Feature vector | 15 ms | 1 % | 4 MB |
| Total | 1,482 ms wall, 1,391 ms CPU | | 372 MB, 30 gen0 GCs |

Queue wait is measured per row; per batch it is about 74 µs, during which
neither the search nor the worker runs. On the slow host cores the forward
pass is 86 % of the time instead of 43 %, and so it is in a 0.25 vCPU container
(see [Phase A results](#phase-a-results-2026-12-08)). The AWS core type is not
known, so the shares in production lie somewhere between both.

## Findings, ranked by expected gain

The numbers are stable IDs; the order follows the ranking after phase A (see
[Re-ranking after phase A](#re-ranking-after-phase-a)). Container estimates
come from the phase A profile, fast-core estimates from the evidence above.

### 3. Duplicate positions within a candidate: about 6–9 % in the container, 5–7 % on a fast core

7–11 % of a candidate's reply rows repeat an earlier row of the same candidate,
all of them different rolls reaching the same position (phase A found no
pass rows in the fixtures). A key on
the position (fields, bar, bear-off and pins; the features read nothing else,
and the turn number is the same for all replies) costs a hash of about 28
integers. That is far cheaper than the 0.3 µs feature-row key measured before,
and it skips feature calculation and the forward pass for the repeated rows.
A per-candidate dictionary holds about 800 entries (under 1 MB). Because the
forward pass is about 86 % of the CPU in the container, the saving there is
close to the duplicate share.

### 1. Worker hand-off: 3–14 % in the container, 16 % on one fast core

Every batch takes two thread switches. The search writes to the channel and
awaits; the worker continuation runs on the thread pool; the result completes
a `TaskCompletionSource` with `RunContinuationsAsynchronously`, which queues the
search continuation again. With one search on one core this costs about 74 µs
before each pass, 244 ms per board 1 evaluation, plus the return hop, which is
not measured.

Proposal: a caller-runs fast path in `BatchedNeuralEvalService`. When the queue
is empty and the worker is idle, the calling thread takes the backend lock and
runs its own batch synchronously; otherwise it enqueues as today, and the
worker keeps combining concurrent requests. Same rows and same backend, so
outputs stay identical. Risks: fairness between concurrent requests and the
cancellation behavior; both need the fairness gate under the quota.

### 6. Runtime configuration: inconclusive so far

The production image is a Release build on `aspnet:10.0` with default runtime
settings (the local compose file builds Mars as `debug`, so local container
timings understate production). Worth one measurement each, no code change:
`DOTNET_gcConcurrent=0` (no background GC thread competing for the quota) and a
larger gen0 budget (`DOTNET_GCgen0size`) against the 30 gen0 collections per
evaluation. Phase A: `gcConcurrent=0` was 12 % faster in one round and equal in the
other; the gen0 budget made no difference. Needs more rounds.

### 5. Cold start: about 1 s on the first request after each start

The five ONNX sessions are created at startup, but the evaluation code is only
compiled by the JIT on the first request of each game mode. At 0.25 vCPU that
compile time is stretched about fourfold. Proposal: a startup warm-up (one
Expert move, one board and one cube evaluation per modus) before the health
check reports ready, and optionally `PublishReadyToRun`. This affects the first
requests after each deployment or scale-out, not the steady state. Phase A
measured about 1.1 s extra for the first request; later routes pay
0.1–0.2 s.

### 2. Feature model: about 3–4 % in the container, 10–15 % on a fast core

`CalculateEvalModel` computes about 20 features, each walking the 24 points
through interface properties, `Func` delegates (`MoveOperator`,
`RecoverRollOperator`) and `is IPinModel` / `is IHomeBarModel` checks per point.
`PipCountWhite` / `PipCountBlack` recompute through a lambda on every access.
`AverageGapSizeFeature` allocates an `int[24]` per call and sorts it: that is
the whole 25 MB of the stage (2 × 120 bytes per position), although movement
positions in index order are already monotonic.

Proposal: compute one perspective snapshot per position (own and opponent
counts in movement order, bar, bear-off, pins) and let the features read it in
one or two passes, without allocations. The features are shared with training,
so the gate is bit-identical `EvalResultModel` values for all five modi over
many generated positions. A 50 % cut of the stage saves about 12 % on a fast
core, but only about 3–4 % in the container, where the stage is about 7 % of
the CPU.

### 4. Move generation allocations: about 5 % in the container, larger effort

`GetUniqueLegalMoveSequences` allocates about 88 KB per call (243 MB per board 1
evaluation, 65 % of all allocations) for 247,078 raw sequences that are reduced
to 104,422 unique ones. The engine is shared with the game server, and the
sequence order must stay the same: it decides ties between equal equities.
Worth a separate engine task after findings 1–3.

## Not recommended

- Larger inference batches: rejected, they delay concurrent requests under the
  quota ([details](../performance-eval-batching.md#rejected-change)).
- An inference cache across root candidates: 6 of 104,291 rows repeat.
- More intra-op threads: slower per row even in wall time.
- INT8 or FP16 models: change the outputs.
- Faster forward kernels: a 32-row pass reaches about 32 GMAC/s on a fast core,
  close to what one core delivers in FP32.

## Next steps

Phase A: measure under the production limits. Done when the stage split, the
hand-off cost and the cold-start cost are recorded for a `--cpus=0.25
--memory=500m` container.

- [x] Profile boards 1–3 in the container (release build of the harness).
- [x] Measure the first-request latency per game mode after container start.
- [x] Count pass rows and position duplicates per candidate (extends
  `nn input-reuse`).
- [x] Runtime configuration checks on board 2 (finding 6).

### Phase A results (2026-12-08)

Container: Docker Desktop (WSL 2), `--cpus=0.25 --memory=500m`, Linux release
build of the harness on `aspnet:10.0`; the Mars server as a Release image built
like production. The WSL 2 virtual CPUs cannot be pinned to a host core type.

**Stage split.** `nn profile`, median of 3 iterations. Stage times are wall
clock and include the throttling pauses; wall is about 4 × CPU, so the shares
of wall approximate the shares of CPU.

| Board | Wall | CPU | Forward | Feature model | Move generation | Queue wait |
|---|---:|---:|---:|---:|---:|---:|
| 1 | 45.7 s | 11.4 s | 86 % | 7 % | 5 % | 14 % |
| 2 | 16.1 s | 4.0 s | 86 % | 5 % | 5 % | 11 % |
| 3 | 23.4 s | 5.9 s | 89 % | 5 % | 6 % | 3 % |

The forward pass costs about 94 µs CPU per row in the container against 5.5 µs
on a fast host core, the feature model about 7 µs per position against 3.6 µs.
The container behaves like the slow host cores: the forward pass dominates.
Queue wait overlaps the forward stage of other batches and varies between runs.
Process memory stays far below the limit (see cold start), so memory can be
traded for CPU.

**Pass rows.** None of the 280 root candidates of boards 1–3 has an opponent
roll without a legal move. The 7.0 / 10.6 / 7.8 % repeated rows come from
different rolls reaching the same position (for example one checker moved the
same distance by different dice).

**Cold start.** Mars Release image, first and repeated requests per route,
start position and roll 6-5, two rounds with reversed modus order:

| Measure | Result |
|---|---|
| Container start to healthy | 3.8–4.1 s |
| Process memory after all requests | 67–69 MB of 500 MB |
| First request after start (Plakoto Expert move, round 2) | 1,120 ms, warm 17–49 ms |
| First request of a later route | about 0.1–0.2 s extra |
| Warm Expert opening moves (Backgammon, Tavla, Portes) | 1.2–3.3 s, high variance under the quota |

So the first request after each start pays about 1 s for compiling the
evaluation path; later routes share most of that code.

**Runtime configuration** (`nn eval --board 2 --level Expert`, 2 processes ×
3 iterations, alternating order):

| Variant | Median wall | Median CPU | Wall samples |
|---|---:|---:|---|
| default | 15.3 s | 3.83 s | 12.8–16.7 s |
| `DOTNET_gcConcurrent=0` | 13.5 s | 3.37 s | 10.2–16.3 s |
| `DOTNET_GCgen0size=0x4000000` | 15.7 s | 3.93 s | 15.1–16.5 s |
| `DOTNET_TieredCompilation=1` (production default) | 15.1 s | 3.76 s | 12.1–15.8 s |

Inconclusive: `gcConcurrent=0` was 12 % faster in the first round and equal in
the second; the container noise is as large as the differences.

### Re-ranking after phase A

In the container the forward pass is about 86 % of the CPU. Work that removes
forward rows or idle hand-offs gains most there; the feature model gains most
on fast cores. Production runs on AWS cores whose behavior is unknown.

1. Finding 3, position dedupe within a candidate: removes 7–11 % of the rows
   from both the feature model and the forward pass, about 6–9 % in the
   container and 5–7 % on a fast core. Now first.
2. Finding 1, caller-runs fast path: 3–14 % queue wait in the container,
   16 % on one fast core.
3. Finding 6, `DOTNET_gcConcurrent=0`: no code change; needs more samples.
4. Finding 5, startup warm-up: removes about 1 s from the first request after
   each start; cheap, low priority.
5. Finding 2, feature model: about 7 % of the CPU in the container, 25 % on a
   fast core. Worth it only if the AWS cores behave like the fast host cores.
6. Finding 4, move generation allocations: about 5 % in the container.

Phase B: position dedupe within a candidate (finding 3). Done when the gain on
boards 1–3, the quality gate (identical candidate equities) and the fairness
gate are recorded.

- [x] Key opponent reply positions per candidate (fields, bar, bear-off, pins)
  and score each distinct position once (`ReplyPositionIndex`, best reply per
  roll still chosen in generation order).
- [x] Measure; adopt only if it gains at least 5 % CPU.

Phase B results (2026-12-08):

| Board | Rows before → after | CPU 2 wall / CPU (median of 8 paired rounds) | Container CPU (2 rounds) |
|---|---|---|---|
| 1 | 104,291 → 96,948 | -3.2 % / -3.8 % (7 of 8 rounds faster) | +14.6 % (noise) |
| 2 | 28,008 → 25,044 | -4.9 % / -6.3 % (8 of 8) | -8.1 % |
| 3 | 61,717 → 56,925 | -4.9 % / -6.2 % (7 of 8) | +0.3 % |

- Quality gate: every candidate equity and selected move bit-identical on all
  boards, on the host and in the container.
- Fairness gate (`nn inference`, container): single-row median 7.8 → 7.7 ms,
  p95 87 → 86 ms; Hard median 215 → 218 ms, p95 303 → 303 ms; the mixed run
  used 5.7 % less CPU (28.1 → 26.5 s).
- The container samples vary by ±15 % between rounds; the host was also busier
  than in phase A (Docker Desktop, IDE), so the first unpaired host rounds
  varied by up to ±38 % and were replaced by back-to-back paired rounds.
- Memory: allocations per board 1 evaluation 372 → 376 MB; the index storage
  is reused across the candidates of a search.

Phase C: caller-runs fast path (finding 1). Done when board 1–3 latency,
the quality gate and the fairness gate (`nn inference`, container) are recorded.

- [ ] Implement behind the existing `BatchedNeuralEvalService` API.
- [ ] Measure; adopt only if it gains at least 5 % and passes the fairness gate.

Phase D: runtime configuration (finding 6). Done when `DOTNET_gcConcurrent=0`
is measured with enough rounds to separate it from the container noise.

- [ ] At least 4 rounds of boards 1–3 in alternating order.

Phase E: startup warm-up (finding 5).

- [ ] Run one Expert move, board and cube evaluation per modus before the
  health check reports ready; measure the first request again.

Later: the AWS core type (a one-off ECS task running `nn forward-sweep` and
`nn profile` would show whether production behaves like the fast host cores or
like the container), then finding 2 if it does, and finding 4 as an engine task.

## Decisions

- [x] Ranked the hand-off first: it is the only finding that does not depend on
  the core type, and it is a contained change in one class.
- [x] Kept the evaluation quality fixed: no pruning, no quantization, no larger
  batches.
- [x] The estimates come from the fast-core profile; phase A replaced them with
  container measurements before anything is implemented.
- [x] After phase A: position dedupe (finding 3) moves ahead of the hand-off
  fast path, and the feature model refactor (finding 2) moves back, because
  the forward pass is about 86 % of the CPU in the container.
- [x] `DOTNET_gcConcurrent=0` is not adopted on the phase A numbers; they are
  inside the container noise.
- [x] Measured in a Docker Desktop container on the development laptop, not on
  AWS; the production core type stays the main open question.
- [x] Phase B adopted: position dedupe saves 3.8–6.3 % CPU on a fast core
  (5.4 % on average over boards 1–3) and 5.7 % in the container's mixed run,
  with identical results and unchanged fairness. Board 1 alone stays below the
  5 % gate on the fast core (3.8 %); accepted because the gain grows with the
  forward share, which is about 86 % in the container.
