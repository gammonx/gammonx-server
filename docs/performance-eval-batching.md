# Evaluation batching performance

This document records how Mars groups feature rows into forward passes, and
why the batch size stays at 32 rows. It covers four measurements:

1. batched 1-ply evaluation (Easy, Medium, Hard), adopted;
2. the forward-pass cost per batch size and thread count;
3. duplicate feature rows within a 2-ply search;
4. larger batches shared across 2-ply candidates, rejected.

Every change was gated on unchanged evaluation quality: the same candidate
equities (tolerance 1e-5) and the same selected move. All measured variants
produced bit-identical candidate equities.

The benchmarks are the `nn` commands of the
[performance harness](../src/GammonX/GammonX.Server.Performance/README.md#neural-benchmarks).
Runtime differences between ONNX Runtime and TorchSharp are recorded in
[performance-inference-runtime.md](performance-inference-runtime.md).

## Summary

- **Batched 1-ply evaluation: adopted.** A 1-ply evaluation predicts its
  candidates in requests of up to 32 rows instead of one forward pass per
  candidate. 1-ply wall time drops by 39–47 % and allocation by 37–40 %, with
  identical scores.
- **Hybrid CPU.** On the development laptop, the forward pass runs about
  8.5 times faster on CPUs 2–9 than on CPUs 0, 1 and 10–13. Unpinned samples
  mix both. Earlier baselines, including
  [performance-inference-runtime.md](performance-inference-runtime.md), were
  taken on the slow cores. Pin benchmark processes with
  `GAMMONX_PERF_AFFINITY`.
- **Batch size.** On a fast core, a 128-row pass costs 12–13 % less per row
  than a 32-row pass. On a slow core, and in a container limited to
  0.25 vCPU, the cost per row does not depend on the batch size.
- **Threads.** Two intra-op threads are slower per row than one, even in
  wall time. Production keeps one thread.
- **Duplicate rows.** 7–11 % of the reply positions within one 2-ply root
  candidate repeat an earlier position of the same candidate. Since
  2026-12-08 the search scores each distinct position once, which saves
  4–6 % CPU with identical results. Across root candidates almost no rows
  repeat (6 of 104,291 on board 1); a cache across candidates is not pursued,
  because it would cost more lookup time than it saves and need 22–84 MB of
  keys per search.
- **Larger batches across candidates: rejected.** A 128-row worker with
  96-row requests streamed across root candidates saves 6–8 % CPU of a 2-ply
  evaluation on a fast core. It fails the fairness gate under the production
  CPU quota: the median latency of a concurrent single-row prediction rises
  from 8 ms to 96 ms. The implementation is kept outside the repository as a
  patch (see [Rejected change](#rejected-change)).

## Environment

| Property | Value |
|---|---|
| Recorded | 2026-12-06 |
| Revisions | `9740ae0` with the uncommitted harness changes; phase 1 baseline on the parent revision |
| Host | Intel Core Ultra 7 265H (16 cores, no SMT), 31 GB RAM, Windows 11 (10.0.26300) |
| Harness | .NET SDK 10.0.403, X64, Release, tiered compilation off |
| Runtime | ONNX Runtime (CPU execution provider, sequential, one intra-op thread unless stated) |
| Container | Docker Desktop 29.9.3 (WSL 2), `mcr.microsoft.com/dotnet/aspnet:10.0`, `--cpus=0.25 --memory=500m` |
| Model | Embedded Backgammon `training_net.onnx`, architecture B (216→384→192→96→5) |
| Fixtures | Backgammon performance boards 1–3 of the harness with their benchmark rolls |

The production Mars container has 0.25 vCPU and 500 MB RAM, so inference
is throttled by the CPU quota.

## Commands

From the repository root, in PowerShell:

```powershell
dotnet build src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release
$env:OMP_NUM_THREADS = "1"; $env:MKL_NUM_THREADS = "1"
$perf = "src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj"

# 1-ply timing, per board 1–3, 3 processes each
dotnet run --project $perf -c Release --no-build -- nn eval --board 1 --level Hard --iterations 50 --backend onnx
# candidate scores for the quality gate, per board and level
$env:GAMMONX_PERF_BOARD = "1"; $env:GAMMONX_PERF_LEVEL = "Hard"
dotnet run --project $perf -c Release --no-build -- nn cpu-case --backend onnx
# forward pass per batch size, pinned to CPU 2 (mask 0x4)
$env:GAMMONX_PERF_AFFINITY = "4"
dotnet run --project $perf -c Release --no-build -- nn forward-sweep --backend onnx
# stage profile and duplicate rows, per board
dotnet run --project $perf -c Release --no-build -- nn profile --board 1 --backend onnx
dotnet run --project $perf -c Release --no-build -- nn input-reuse --board 1 --backend onnx
# fairness: two Expert searches plus single-row and Hard probes
dotnet run --project $perf -c Release --no-build -- nn inference --backend onnx
```

The container runs used a `linux-x64` publish of the harness mounted into
`mcr.microsoft.com/dotnet/aspnet:10.0` with `--cpus=0.25 --memory=500m`.

## Batched 1-ply evaluation

Before, a 1-ply evaluation called `PredictAsync` once per candidate. Now it
extracts the features of all candidates into reusable buffers and sends
requests of up to 32 rows. Unpinned, 3 processes × 50 iterations per board:

| Board | Candidates | Median before → after | p95 before → after | Allocated before → after |
|---|---:|---|---|---|
| 1 | 131 | 13.19 → 7.77 ms (-41 %) | 28.6 → 17.6 ms | 995 → 602 KB |
| 2 | 53 | 5.60 → 3.39 ms (-39 %) | 14.1 → 8.0 ms | 334 → 199 KB |
| 3 | 96 | 9.93 → 5.31 ms (-47 %) | 22.6 → 12.0 ms | 745 → 467 KB |

Every candidate score at Hard and Expert was identical to the baseline, and
the selected moves were unchanged. The 2-ply evaluation is unaffected.

## Core types of the development host

`nn forward-sweep` with batch size 32, pinned to one logical CPU each:

| CPUs | µs per row |
|---|---:|
| 2–9 | 5.4–5.7 |
| 0, 1, 10–13 | 46–48 |
| 14, 15 | did not finish within 90 s |

On the fast cores a 32-row pass delivers about 32 GMAC/s, a plausible rate for
one modern core. The slow cores reach about 3.7 GMAC/s. The cause was not
investigated. The forward time of 1.5 ms per 32-row pass in the runtime
baseline matches the slow group.

On CPU 2, a board 1 2-ply evaluation takes 1.34 s instead of about 6 s. The
forward pass is 39–43 % of it there (`nn profile`), not the 86–87 % measured on
the slow cores:

| Board | 2-ply wall ms | Forward ms | Feature model ms | Move generation ms |
|---|---:|---:|---:|---:|
| 1 | 1,344 | 580 | 333 | 260 |
| 2 | 387 | 150 | 91 | 99 |
| 3 | 789 | 335 | 198 | 158 |

## Forward pass per batch size

Real 2-ply feature rows of board 1 through `BatchedNeuralEvalService`. Each
size ran in ascending and descending order; every size reproduced the
single-row outputs exactly. Median µs per row:

| Batch size | 1 | 8 | 16 | 32 | 48 | 64 | 96 | 128 | 192 | 256 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Fast core (CPU 2), 3 processes | 35.1 | 8.07 | 6.21 | 5.47 | 5.13 | 4.96 | 4.86 | 4.79 | 4.67 | 4.66 |
| vs 32 | | +48 % | +14 % | | -6 % | -9 % | -11 % | -12 % | -15 % | -15 % |
| Slow core (CPU 0), 2 processes | 73.0 | 49.8 | 47.3 | 46.7 | 46.3 | 46.3 | 46.4 | 46.2 | 46.2 | 46.0 |
| Container, 0.25 vCPU, CPU µs per row, 2 rounds | | | | 104–107 | | | 103–110 | 109–110 | | |

In the container, the WSL 2 virtual CPUs cannot be pinned to a core type.
Its cost per row is above the slow cores and does not drop with the batch
size.

Two intra-op threads, pinned to CPUs 2 and 3, take 6.11 / 5.26 / 4.96 µs per
row at 32 / 64 / 128 rows, against 5.37 / 4.92 / 4.71 µs with one thread on
CPU 2.

End to end within the 32-row request cap (`nn cpu-case`, CPU 2), 32 rows is the
fastest size: board 1 takes 1,557 / 1,343 / 1,290 ms at 8 / 16 / 32 rows.

## Duplicate feature rows

`nn input-reuse` counts the rows of each root candidate's 2-ply search that
repeat an earlier row of the same candidate:

| Board | Rows | Unique | Duplicates | Share |
|---|---:|---:|---:|---:|
| 1 | 104,291 | 96,948 | 7,343 | 7.0 % |
| 2 | 28,008 | 25,044 | 2,964 | 10.6 % |
| 3 | 61,717 | 56,925 | 4,792 | 7.8 % |

Almost all duplicates come from different opponent rolls that lead to the
same position.

Across root candidates, the same command counts the rows that are new for
their candidate but repeat a row of an earlier candidate (CPU 2, recorded
2026-12-08):

| Board | Root candidates | Repeats of an earlier candidate | Unique rows of the search | Exact keys |
|---|---:|---:|---:|---:|
| 1 | 131 | 6 (0.006 %) | 96,942 | 84 MB |
| 2 | 53 | 0 | 25,044 | 22 MB |
| 3 | 96 | 0 | 56,925 | 49 MB |

The Backgammon features depend only on the position, the perspective and the
turn number, so a repeat across candidates needs a transposition: two root
moves whose opponent replies end in the same position, which requires hits.
An exact-key lookup (hash and bitwise compare of 216 floats) costs 0.27–0.34 µs
per row on CPU 2. On board 1 a cache shared by all candidates would save
6 forward rows (about 30 µs) and spend about 35 ms on lookups, 2.6 % of the
2-ply evaluation, and it would hold 84 MB of keys per concurrent search
against the 500 MB container limit. It is not pursued. Only the Backgammon
model was measured.

### Repeated positions within a candidate

Since 2026-12-08, `TwoPlySearchEvaluator` scores each distinct opponent reply
position of a root candidate once (`ReplyPositionIndex`). The key holds the
fields, pins, bar and bear-off counts: the only state the evaluation reads that
replies change. Every reply takes the score of its position, and the best
reply per roll is still chosen in generation order, so ties resolve as before.

| Board | Rows before → after | CPU 2: wall / CPU, median of 8 paired rounds | New faster in |
|---|---|---|---|
| 1 | 104,291 → 96,948 (-7.0 %) | -3.2 % / -3.8 % | 7 of 8 rounds |
| 2 | 28,008 → 25,044 (-10.6 %) | -4.9 % / -6.3 % | 8 of 8 rounds |
| 3 | 61,717 → 56,925 (-7.8 %) | -4.9 % / -6.2 % | 7 of 8 rounds |

Every candidate equity and the selected move stayed bit-identical, on the host
and in the 0.25 vCPU container. In the container the timing samples varied by
±15 % between rounds and do not separate the change; the mixed fairness run
(two concurrent board 1 searches with probes) used 5.7 % less CPU (28.1 →
26.5 s), with unchanged probe latencies (single-row median 7.8 → 7.7 ms, Hard
median 215 → 218 ms). The fixtures contain no passes; all repeats come from
different rolls that reach the same position.

## Rejected change

The change combined three parts:

- a worker limit of 128 rows (`BatchedNeuralEvalService.DefaultMaxBatchSize`);
- a request cap of 96 rows, so that a single-row or small request queued
  behind a full search request joins the same pass;
- a 2-ply search that streams the reply rows of all root candidates through
  shared batches, so that only the last batch of a search is partial.

The candidate equities stayed identical.

**CPU time** (CPU 2, 3 processes × 3 iterations, median, relative to the
current 32-row worker):

| Board | 32 rows streamed across candidates | 128-row worker, 96-row requests |
|---|---|---|
| 1 | +0.3 % wall, -1.3 % CPU | -3.4 % wall, -6.3 % CPU |
| 2 | -0.5 % wall, 0.0 % CPU | -6.8 % wall, -8.3 % CPU |
| 3 | -1.4 % wall, 0.0 % CPU | -7.0 % wall, -6.4 % CPU |

The gain needs the larger batches; streaming alone saves nothing measurable.
Board 1 reached a 5 % gain in only one of three rounds. On the slow core
(CPU 0) board 1 did not change (5,369 → 5,401 ms wall). Process memory grew by
at most 1 MB.

**Fairness.** `nn inference` runs two concurrent Expert evaluations of board 1
while it measures single-row predictions and Hard evaluations on the same
worker. Latencies are the median over rounds, wall is the whole mixed run:

| Setup | Worker | Single-row median / p95 | Hard median / p95 | Wall |
|---|---|---|---|---|
| One fast core | 32 rows | 0.27 / 1.6 ms | 5.1 / 10.0 ms | 2.72 s |
| One fast core | 128 / 96 rows | 0.52 / 2.3 ms | 5.3 / 13.9 ms | 2.55 s |
| Container, 0.25 vCPU | 32 rows | 8.2 / 87 ms | 215 / 302 ms | 111 s |
| Container, 0.25 vCPU | 128 / 96 rows | 96 / 183 ms | 252 / 388 ms | 110 s |

Under the CPU quota a 96-row pass blocks concurrent small requests for tens of
milliseconds, while the total throughput does not improve. The gate (single-row
p95 at most +10 % or +0.1 ms) fails, so the worker stays at 32 rows.

The implementation is preserved as `out/eval-batching-phase4.patch` (git
ignored, only on the machine that recorded these results). It applies with
`git apply out/eval-batching-phase4.patch` to the revision recorded above.

## Caveats

- **Host versus production.** The laptop has two very different core types,
  and the container cannot pin its virtual CPUs. Production runs on AWS cores
  whose behavior was not measured; the decision rests on the container
  fairness result, which applies to any core type under the quota.
- **Few iterations for 2-ply.** 2-ply timings use 3 iterations per process;
  samples of the same configuration vary by several percent between
  processes.
- **One modus.** All timings use the Backgammon model. Fevga and Plakoto
  were covered by the unit tests only.
