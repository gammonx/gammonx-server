# Game-server performance baselines

Opt-in .NET 10 console benchmarks for the game server and Mars neural evaluation. The game-server benchmarks run when called with the options below. Use the `nn` subcommand for neural benchmarks and tuning studies.

The T0 baseline recorded 35,370 legal sequences, a 3,115,575-byte SignalR message and 86.4 MB allocated for a repository-level turn on the Backgammon spread fixture. An attached metrics listener added 32 bytes per measured serialization across all 12 fixtures.

## Run from the repository root

Generate a local baseline for the current revision with the .NET 10 SDK. The runner creates the output directory.

```powershell
dotnet run --project src/GammonX/GammonX.Server.Performance -c Release -- --iterations 30 --warmup 5 --telemetry off --output out/performance/baseline.json --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local
```

To measure the overhead of an attached listener, compare a second run against that file.

```powershell
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --iterations 30 --warmup 5 --telemetry on --compare out/performance/baseline.json --output out/performance/observed.json --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local
```

Run sequentially, with tests/builds and other CPU-intensive work stopped. For optimization comparisons, use the same `--telemetry` value, environment, fixture version, warmup, and repetitions on both revisions. The off/on comparison above specifically estimates the cost of an attached lightweight metric listener; it is not an optimization result or an exporter overhead measurement.

`--cache-type local|distributed` (default `local`) selects the match session repository used by the repository stages; see [Cache type](#cache-type).

`--cpu-limit` and `--memory-limit-mb` record descriptive resource limits; they do not enforce them. Supply the actual limits when running inside a constrained container. `LogicalProcessors` records what the runtime sees, which is not necessarily the CPU quota. The project disables tiered compilation for stable small samples, and records the runtime, OS, architecture, GC mode, build configuration, assembly revision and module IDs. Uncommitted source changes are reflected by module IDs; assembly revision alone does not identify the working tree.

The executable refuses Debug builds. Default warmup is 5 and measured repetitions are 30. Output is a machine-readable JSON file plus a console table. `--compare` also writes `<output>.comparison.json` with absolute measurements and percentage changes; positive changes mean increases. It checks fixture identities, dice, history, sequence counts, warmup and iterations. It permits payload sizes to change, so future wire-format optimizations can be compared. Compare the recorded environment metadata before interpreting timings.

## Fixtures and stages

- Opening positions with 1-2 and double ones for Backgammon, Portes, Plakoto, Fevga and Tavla.
- Constructed Backgammon spread position: white has one checker on each field 2 through 16, black has 15 on field 23, and double ones are rolled. This is a branching stress fixture, not a measured production distribution.
- Backgammon opening position with 1,000 synthetic roll-history events followed by a 1-2 roll. The rolled-state metadata therefore records 1,001 history events.
- Fixed IDs and dice make sizes and move counts reproducible. Real load-test positions were not available; add versioned, anonymized fixtures when available.

Stages:

| Stage | Included work |
|---|---|
| `generate` | Engine legal-sequence generation on the unrolled board; traversal restores the board/history |
| `move-command` | Resolve and apply the first requested move on a rolled game. Fixture cloning happens before timing. |
| `clone` | Deep clone of the prepared, rolled game |
| `payload` | Detached active-white-player payload, including one full generation from its position |
| `project-generated` | Project the same position with an already generated list |
| `active-query`, `waiting-query` | Repeated reads of one committed rolled match through the repository lease, once per sample |
| `serialize` | Production JSON protocol/options, event contract and SignalR envelope; fresh output buffer per operation |
| `repository-turn` | Backgammon only: roll, individual legal moves, end turn, per-command leases and commits, payloads and SignalR serialization for both players, then repository removal |

The turn stage exercises the repository/model/serialization path without a SignalR host, transport, timers, authentication, bot inference or SQS. It includes small harness helper allocations and final removal; it is not a latency benchmark for a deployed hub. Each iteration prepares a fresh match outside the measured section. Other stages reuse an unchanged prepared fixture. Buffer growth is included in serialization allocation; output capacity is not retained between standalone serialization samples.

`FullGenerations` counts full server enumerations in a separate untimed replay. The direct engine `generate` stage performs one enumeration. `LeaseHoldMs` sums repository lease time in that replay. The timed samples run with the selected telemetry setting.

With `--cache-type local`, `AllocatedBytes` uses current-thread allocation around synchronous operations only, and the repository stages check that uncontended lease acquisition completes synchronously. The repository stages go through `IMatchSessionRepository`, like the hub does; this adds 72 bytes per lease acquisition compared with calling the concrete repository. Do not extend these measurements across arbitrary asynchronous I/O without changing the allocation method. Mean/p95 are descriptive measurements, never unit-test timing thresholds.

`WireBytes` is the prepared rolled active-player **SignalR message** size, including its envelope/separator, repeated as fixture metadata on each stage. It is not the cumulative traffic of a full turn. It differs from the earlier handover probe, which serialized a bare payload using default JSON options.

Runtime totals cover the entire run, including warmup, fixture preparation, sampling and console output. They include CPU seconds/core equivalents, total allocation/rate, GC pauses/collections, first-chance exception count, and thread-pool queue length sampled every 100 ms. Short queue spikes can be missed. These totals must not be presented as the cost of measured stage operations alone. The normal production app does not install the benchmark's first-chance exception handler or sampling timer.

## Cache type

`--cache-type` mirrors `GAME_SERVICE__CACHE_TYPE`. Only `repository-turn`, `active-query` and `waiting-query` use the repository. The other stages are the same in both modes and serve as a noise control when the two runs are compared.

- `local` uses `LocalMatchSessionRepository` with fixed match and player IDs. Lease acquisition must complete synchronously.
- `distributed` uses `DistMatchSessionRepository`, wired through the production `AddMatchmakingServices`, so it gets the same HTTP client, SigV4 signing, timeouts and retries as the game server. `--repository-url` (default `http://localhost:4566/restapis/gammonx/dev/_user_request_/`) and `--repository-region` (default `eu-central-1`) correspond to `REPOSITORY__BASEURL` and `REPOSITORY__REGION`. Requests are signed with the fixed LocalStack key `local`; the default AWS credential chain is never consulted.
  - Each prepared match first pairs two fresh players through the lobby `join` and `pair` operations, because a distributed session may only start from a live lobby. The lobby ID becomes the match ID.
  - Lobby setup, match creation and cleanup are part of the untimed preparation. Query matches are removed after their stage, and turn matches at the end of each turn.
  - `AllocatedBytes` counts process-wide allocations (`GC.GetTotalAllocatedBytes(true)`), because HTTP continuations run on thread-pool threads. It therefore includes background allocations of the harness and HTTP stack. Metadata records `CacheType`, `AllocationScope` and `RepositoryUrl`.
  - Distributed mode needs the LocalStack API Gateway and DynamoDB Local (`docker compose up -d aws-stack-local dynamodb-local`, with `src/GammonX/GammonX.Lambda/bin/zip/lambda.zip` built by `scripts/lambda-zip.sh`). The runner aborts with a clear error if a probe turn fails.

```powershell
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --cache-type distributed --iterations 30 --warmup 5 --telemetry off --compare out/performance/cache-local.json --output out/performance/cache-distributed.json --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local
```

Recorded results and their interpretation: [cache type performance baseline](../../../docs/performance-cache-type.md).

## Paired bot-turn diagnostic

```powershell
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- --bot-turns on --iterations 30 --warmup 5 --telemetry off --output out/performance/bot-turns.json --cpu-limit unconstrained-local --memory-limit-mb unconstrained-local
```

`--bot-turns on` measures three bot paths on each fixture. `bot-turn-deferred` replays a complete preselected batch. `bot-turn-eager` replays it while also generating the list at every playable position. `bot-turn-fallback` generates one local batch after rolling. The three paths include a game clone and serialization for the human opponent at each publication. The eager stage uses the current snapshot representation. Its allocation differs from historical runs that also cloned stored sequences. `WireBytes` records the prepared observer message. Fixture preparation, Mars inference, leases and transport are outside these bot stages.

## Neural benchmarks

The `nn` subcommand measures Mars neural evaluation in-process. `nn --help` lists the commands and their options. Like the game-server benchmarks, it refuses Debug builds.

```powershell
$env:OMP_NUM_THREADS = "1"; $env:MKL_NUM_THREADS = "1"
dotnet run --project src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release --no-build -- nn eval --board 3 --level Expert --backend onnx
```

- `--backend torchsharp|onnx` selects the inference runtime. It defaults to `GAMMONX_PERF_BACKEND`, then `torchsharp`. TorchSharp loads the embedded `training_net.dat`; ONNX Runtime loads the converted `training_net.onnx` of the same model. All commands except `engine` (no inference) and `compare-backends` (always both) accept it. The `cpu-tuning` study passes it to its child processes through `GAMMONX_PERF_BACKEND`.
- `--iterations N` (`engine` and `eval`) sets the number of measured iterations after the warmup; it defaults to 3. Short workloads such as `--level Hard` need more samples, for example `--iterations 50`.
- Both runtimes take their intra-op thread count from `MKL_NUM_THREADS`, then `OMP_NUM_THREADS`. libtorch reads the variables itself and defaults to the physical core count; ONNX Runtime defaults to one thread and runs sequentially, so its inter-op count is always 1. Production uses one thread. Each run prints the effective values as `Backend=…; IntraOpThreads=…; InterOpThreads=…`.
- `nn cpu-case` measures one configuration per process. It reads `GAMMONX_PERF_BOARD`, `GAMMONX_PERF_BATCH_SIZE` (worker limit, default `BatchedNeuralEvalService.DefaultMaxBatchSize`), `GAMMONX_PERF_PHASE` and `GAMMONX_PERF_LEVEL` (`Hard` or `Expert`, default `Expert`), and prints every candidate score as a `TUNING_CANDIDATE` line.
- `nn forward-sweep` captures 4,096 real 2-ply feature rows of board 1 and measures the forward pass through `BatchedNeuralEvalService` for batch sizes 1 to 256 (`FORWARD_SWEEP` lines, µs per row). Every size must reproduce the single-row outputs. `GAMMONX_PERF_SWEEP_SIZES` (for example `32,128`) limits the sizes.
- `nn profile` also samples the allocations of the measured iterations by type (`PROFILE_ALLOCATION_TYPE` lines, the 40 largest types and the total). The runtime reports one sample per about 100 KB allocated across all threads, so the bytes per type are an estimate; use them to attribute allocations to their sources, and the stage lines for exact per-stage bytes.
- `nn input-reuse` evaluates every root candidate of a board at Expert and reports duplicate feature rows per candidate (`DUPLICATES` lines, including `cross_candidate_duplicates`, the rows that repeat a row of an earlier candidate, `pass_rows`, the opponent rolls without a legal move, and `skipped_repeats`, the replies whose position the search already scored for that candidate and therefore does not send again). The `SEARCH` line reports the unique rows of the whole search, the size of their exact keys and the cost of one exact-key lookup.
- `nn feature-parity --write PATH` records the feature model and the feature vector of 2,000 generated positions per game modus (seeded random games, both perspectives); `nn feature-parity --check PATH` recomputes them and fails on any bit difference. Write the reference before a feature refactoring and check after it; the reference is about 66 MB.
- `nn movegen-parity --write PATH` records the move generation results of 1,000 generated positions per game modus (seeded random games, both colors, all 21 rolls): the unique sequences, the moves the server's move resolution returns for their first moves and leading chains, and `CanUseAnyRoll` in full, plus the count and a SHA-256 prefix of all legal sequences and of the visit order of `ExploreLegalMoveSequences`. `nn movegen-parity --check PATH` recomputes them and fails on any difference in content or order. Write the reference before an engine refactoring and check after it; the reference is about 160 MB and takes about 2 minutes.
- `nn cold-start-requests` prints one Mars request body per game modus and route (`REQUEST,modus,route,json`: Expert and Hard move, Expert board evaluation; start position, roll 6-5), for timing the first requests against a freshly started Mars server.
- `nn inference` runs two concurrent Expert evaluations and, meanwhile, single-row predictions and Hard evaluations on the same worker. The `MIXED` line reports their latency (median, p95, worst case) as the fairness measure. `GAMMONX_PERF_BATCH_SIZE` sets the worker limit.
- `GAMMONX_PERF_AFFINITY` (hexadecimal processor mask, all `nn` commands) pins the process to the given processors. On hybrid CPUs, performance and efficiency cores run the forward pass at very different speeds, so unpinned samples mix both.
- `nn analysis [--games N] [--parallelism N]` plays N seeded 1-ply self-play games per game modus with the real net, writes them as MAT and analyses each game at 1-ply and 2-ply like the Mars analysis endpoint (replay, checker and cube grading, luck over all 21 rolls). Each `ANALYSIS` line reports the turns, the decisions (all and counted), the wall and CPU time in ms and the size of the base64 history of the request. `--parallelism` (default 2) is the number of decisions analysed in parallel, as `ANALYSIS__MAX_DEGREE_OF_PARALLELISM`.
- `nn analysis-match [--match-length N] [--parallelism N]` plays one seeded 1-ply self-play match per variant (Backgammon, Tavla, and Tavli rotating Portes, Plakoto and Fevga) until a player reaches N points (default 7). It writes the match as match MAT and analyses it like the Mars match analysis endpoint: the match is replayed with the score of every game, and the games are analysed one after another at 1-ply and 2-ply. Each `ANALYSIS_MATCH` line reports the games, turns and decisions (all and counted), the wall and CPU time in ms and the size of the base64 match history of the request.
- `nn compare-backends` evaluates Backgammon boards 1–3 and the opening position of every modus at Hard and Expert with both runtimes. Every TorchSharp batch is also sent to ONNX Runtime. Each `COMPARE` line reports the largest output and equity difference, the gap between the two best candidates, and whether both runtimes select the same move. `COMPARE_SUMMARY` aggregates all fixtures.

Recorded results and their interpretation: [inference runtime performance baseline](../../../docs/performance-inference-runtime.md) and [evaluation batching](../../../docs/performance-eval-batching.md).

## Production telemetry

The `GammonX.Server` meter is available without an exporter package. Attach a .NET metrics listener, `dotnet-counters`, or an existing exporter configured to subscribe to that meter. No metric includes player ID, match ID, connection ID, URI, or command arguments as labels. Matching IDs are used only in correlated error logs.

| Instrument | Type / units | Meaning |
|---|---|---|
| `gammonx.server.command.duration` | Histogram, ms | Hub invocation/connect/disconnect elapsed time, `operation` = resolved method name or lifecycle name |
| `gammonx.server.moves.duration` | Histogram, ms | GameSession legal-move calculation, including replacing the move list |
| `gammonx.server.moves.sequences` | Histogram, sequences | Returned legal-sequence count |
| `gammonx.server.lease.wait` | Histogram, ms | Lease acquisition including registry access and semaphore wait |
| `gammonx.server.lease.hold` | Histogram, ms | Lease lifetime, recorded once on disposal |
| `gammonx.server.external.duration` | Histogram, ms | `operation` = `signalr.send`, `mars.move`, `mars.cube`, `mars.board`, `sqs.send`, `sqs.batch`, `sqs.fifo_batch`; includes retries, serialization/deserialization within each measured call |
| `gammonx.server.message.serialized_size` | Histogram, bytes | Actual JSON protocol bytes serialized; no second serialization and no content labels |
| `gammonx.server.matches.active` | Observable gauge | Stored match count, including pre-start sessions |
| `gammonx.server.lobbies.pending` | Observable gauge | Unique stored lobbies across normal/ranked/bot modes; aliases are not counted separately |
| `gammonx.server.deadlines.registered` | Observable gauge | Current turn/disconnect registrations, including deliberately retained disconnected markers |
| `gammonx.server.timer.tasks` | Observable gauge | Started timer tasks that have not finished; includes asynchronous delays and callback waits |
| `gammonx.server.timer.callbacks.active` | Observable gauge | Expiry handlers in progress, including waits for match leases and I/O; excludes sleeping timer tasks |
| `gammonx.server.bot.fallbacks` | Counter | Fallback decisions, `operation` = `move`, `cube.offer`, `cube.take`, `move.expert_to_hard` |
| `gammonx.server.bot.recoveries` | Counter | Bot turns resumed on reconnect and automatic local recovery attempts |

Durations are inclusive elapsed time, not CPU time. Nested durations overlap. Hub methods catch many errors internally, so command completion does not imply game-command success. HTTP/SQS duration counts failed calls too. Health probes are outside these external-call measurements.

Message size is measured where SignalR actually serializes. Cached serialization may serve multiple recipients; the histogram is neither recipient count nor network egress. WebSocket framing, TLS, compression and retries are not counted. With no listener, `WriteMessage` directly forwards to the original JSON protocol. With a listener, its counting writer has constant-size overhead independent of the number of moves and does not copy the payload.

Gauges read current counts rather than replaying process-start deltas, so a late-attaching collector sees current state. Counts do not clone games or enumerate their histories/move lists. The host owns and disposes the state-observation meter. Histogram recording starts when subscribed; durations already in progress at subscription may not be captured.

## Capture during a load test

Use an installed compatible `dotnet-counters` tool. .NET 10 also supports `dnx dotnet-counters ...` if downloading the tool is appropriate for the environment. Run inside the container or another context with access to the target runtime's diagnostic socket; network reachability alone does not provide diagnostics access.

```powershell
dotnet-counters ps
# Set this to the game-server PID, not the Mars PID.
$serverProcessId = 1234
dotnet-counters collect --process-id $serverProcessId --counters System.Runtime,GammonX.Server --refresh-interval 1 --format json --output out/performance/load-counters.json
```

Stop collection after the workload and cooldown. Capture `System.Runtime` allocation rate, GC pauses/collections, CPU, exceptions and thread-pool queue length alongside the custom meter. Record deployed commit, CPU/memory quota, client command rate, bot/human mix and active variant distribution. For stack attribution, collect a CPU trace separately; this implementation does not establish the production saturation cause.

References: [dotnet-counters](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-counters), [runtime metrics](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/built-in-metrics-runtime).

## Focused correctness checks

```powershell
dotnet test src/GammonX/GammonX.Server.Tests/GammonX.Server.Tests.csproj --filter "FullyQualifiedName~ServerMetricsTests|FullyQualifiedName~MatchSessionRepositoryTests|FullyQualifiedName~CancellationTokenServiceTests|FullyQualifiedName~LobbyCleanupTests|FullyQualifiedName~SqsWorkQueueTests|FullyQualifiedName~MarsClientTests"
```

The tests verify unchanged protocol bytes and parsing, one serialization per message, duration recording on failure, single lease-disposal measurement, returned sequence counts, and late-observer/current-state behavior. Keep benchmarks separate from these tests.
