## ONNX Runtime inference for Mars.Server

Status: phase 0 done; phases 1–7 planned.

Mars.Server switches its production inference from TorchSharp to ONNX Runtime
(CPU). The Mars training app keeps TorchSharp for training and for its own
inference. Trained `.dat` models are converted to `.onnx` with a Python script.

### Decisions

- **Production runtime:** `GammonX.Mars.Server` runs inference with ONNX Runtime
  (`Microsoft.ML.OnnxRuntime`, CPU execution provider).
- **Training stays on TorchSharp:** `GammonX.Mars.Training` keeps TorchSharp for
  training *and* inference (self-play generation, tournaments, trajectory audits).
- **Conversion:** a Python script converts `.dat` + `.dat.meta.json` to `.onnx`.
  TorchSharp has no ONNX exporter, and the training app gets no conversion mode.
- **Backends are build-time alternatives:** both backends implement the same
  abstraction from the base library. Mars.Server references exactly one backend.
  There is no runtime switch; switching means changing the project reference,
  one composition method, and the embedded model files.
- **Out of scope:** WebAssembly or NativeAOT clients, and a managed C# forward
  pass. Even if a client engine never happens, the server profits from the switch.
- **AWS infrastructure is fixed:** only the Mars container image changes. See
  [Deployment constraints](#deployment-constraints).
- **Cleanup in the same change:** remove unused packages and code made obsolete by
  the refactoring (see [AGENTS.md](../../AGENTS.md#removing-obsolete-code)).

### Motivation

Recorded in the latency review
[`latency-review-20261101/review.trx`](../../src/GammonX/GammonX.Mars.NN.Tests/Performance/TestResults/latency-review-20261101/review.trx)
(Board3, 2-ply, Expert, 16 Torch threads):

| Measure | Value |
|---|---|
| Wall time per decision | 1.30–1.49 s |
| `Forward` stage (cumulative) | 0.94–1.06 s, about 70% of wall time |
| Forward passes / predicted rows | 2,684 / 61,717 (average batch ≈ 23 rows) |
| Time per forward pass | ≈ 0.37 ms |
| CPU time per decision | 11.9–12.8 s |

The networks are small four-layer MLPs (Backgammon B: 216→384→192→96→5). Each
TorchSharp forward pass issues about 20 separate native tensor operations, each a
P/Invoke plus a native allocation
([DefaultNet.forward](../../src/GammonX/GammonX.Mars.NN/Nets/DefaultNet.cs#L82-L114)).
ONNX Runtime runs the whole graph in one `Run` call with fused `Gemm`/`Relu`
kernels. The data above was measured with 16 threads; production runs with 1, so
the real comparison is part of this plan (phase 5).

Beyond latency, the native libtorch payload is 440 MB for linux-x64 alone
(`libtorch_cpu.so`), while ONNX Runtime's native library is about an order of
magnitude smaller.

### Deployment constraints

The AWS infrastructure (gammonx-iaas) is not changed. The new image must keep
this contract:

| Contract | Current value | Source | Plan |
|---|---|---|---|
| CPU architecture | `linux/amd64` | [push-images.sh](../../scripts/push-images.sh) (must match `runtime_platform.cpu_architecture` in gammonx-iaas) | keep amd64. ONNX Runtime also ships linux-arm64 (Graviton), but moving needs an infra change: future option only |
| Base image | Debian `aspnet:10.0` (glibc) | [Dockerfile](../../src/GammonX/Dockerfile) | keep. ONNX Runtime's linux-x64 binaries need glibc; no Alpine switch |
| Port | 8083 (`EXPOSE`, `ASPNETCORE_HTTP_PORTS`) | Dockerfile, docker-compose | unchanged |
| Base path | `SERVICE__BASEPATH=/bot/mars` | docker-compose / task definition | unchanged |
| Health check | `curl -f http://localhost:8083/bot/mars/health` (image and ECS container health check) | Dockerfile | keep `curl` in the image |
| User | non-root `1001:1001` | Dockerfile | unchanged |
| HTTP API | `GET /api/eval`, `POST /api/eval/board`, `/api/eval/move`, `/api/eval/cube` and their payloads | [EvalController](../../src/GammonX/GammonX.Mars.Server/Controllers/EvalController.cs) | unchanged; `GammonX.Server`'s `MarsClient` is not touched |
| Thread settings | `OMP_NUM_THREADS=1`, `MKL_NUM_THREADS=1` (image `ENV`, maybe also the task definition) | Dockerfile, [TorchSharpRuntime.cs](../../src/GammonX/GammonX.Mars.Server/TorchSharpRuntime.cs) | keep reading the same names with the same precedence and default for the ONNX Runtime intra-op thread count. `TORCH_INTEROP_THREADS` loses its meaning (sequential execution) and is ignored. No new required variables |
| ECR repository, push script | `marsservice`, `mars-server-final` target | push-images.sh | unchanged; only the platform comment is updated |
| Task CPU/memory | defined in gammonx-iaas | – | unchanged; ONNX Runtime has a smaller footprint |

### Target architecture

#### Projects

| Project | Contents | References |
|---|---|---|
| `GammonX.Mars.NN` (base) | features, feature vector extractors, models, feature eval services, `TwoPlySearchEvaluator`, match equity, `INeuralEvalService`, `BatchedNeuralEvalService`, `INetInferenceBackend`, `NetModelMetadata`, `NetTrainingMetadata`, `NetArchitecture`, `GameOutcomeOutputMode` | Engine, Models, Diagnostics, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Hosting.Abstractions` |
| `GammonX.Mars.NN.TorchSharp` (new) | `INetModel`, `NetModel`, `DefaultNet`, `FevgaNet`, `PlakotoNet`, `NetModelFactory`, `TorchSharpInferenceBackend` | `GammonX.Mars.NN`, `TorchSharp-cpu` |
| `GammonX.Mars.NN.Onnx` (new) | `OnnxInferenceBackend`, `OnnxInferenceOptions`, ONNX model metadata reading and validation | `GammonX.Mars.NN`, `Microsoft.ML.OnnxRuntime` |
| `GammonX.Mars.Server` | host, controllers, embedded `.onnx` models, inference thread configuration | `GammonX.Mars.NN.Onnx` |
| `GammonX.Mars.Training` | unchanged behavior | `GammonX.Mars.NN.TorchSharp` |
| `GammonX.Server.Performance` | benchmarks for both backends | both backends |

Namespaces follow the project roots (`GammonX.Mars.NN.TorchSharp.Nets`,
`GammonX.Mars.NN.Onnx.Services`, …). Inside `GammonX.Mars.NN.TorchSharp.*`, the
identifier `TorchSharp` resolves to the project's own namespace first. Keep
`using static TorchSharp.torch;` at file level or write `global::TorchSharp`
instead of fully qualified `TorchSharp.torch.*` names; this also applies to the
test namespace `GammonX.Mars.NN.TorchSharp.Tests`.

#### Inference seam

The seam is the forward pass, not `INeuralEvalService`.
`BatchedNeuralEvalService` (channel batching, cancellation, metrics, fan-out)
stays in the base library and is shared by both backends.

```csharp
namespace GammonX.Mars.NN.Nets;

/// <summary>
/// Evaluates batches of feature rows with a loaded neural network.
/// </summary>
public interface INetInferenceBackend : IDisposable
{
    /// <summary>
    /// Gets the metadata of the loaded network, including its physical output width.
    /// </summary>
    NetModelMetadata Metadata { get; }

    /// <summary>
    /// Gets the number of input features per row.
    /// </summary>
    int FeatureCount { get; }

    /// <summary>
    /// Evaluates <paramref name="rowCount"/> rows and writes
    /// <c>rowCount * Metadata.OutputCount</c> values in physical head order.
    /// </summary>
    /// <param name="input">The row-major input of <c>rowCount * FeatureCount</c> values.</param>
    /// <param name="rowCount">The number of rows to evaluate.</param>
    /// <param name="output">The destination for the predicted values.</param>
    void Run(ReadOnlySpan<float> input, int rowCount, Span<float> output);
}
```

- `BatchedNeuralEvalService` gets a public constructor
  `(INetInferenceBackend backend, IFeatureVectorExtractor extractor, int maxBatchSize)`.
  It validates `backend.FeatureCount == extractor.FeatureCount` and owns and
  disposes the backend. It keeps one reusable managed input buffer and one output
  buffer sized for `maxBatchSize`, wraps the `Run` call in the existing
  `EvaluationMetrics.Forward` measurement, and keeps converting results with
  `GameOutcomeModel.ToCanonical`.
- `Run` is called only from the service's single worker. Backends do not need to
  support concurrent `Run` calls on one instance.
- Each backend project offers one static factory that returns a ready
  `BatchedNeuralEvalService` for a modus and a model (path or stream), so call
  sites don't repeat the composition.

#### TorchSharp backend

- `TorchSharpInferenceBackend` wraps an `INetModel` and a `Device`. It runs
  `no_grad`, reuses one CPU input tensor (grown to the largest batch seen, as the
  service does today), allocates per batch on CUDA, copies the result to the CPU
  and validates the output shape as today.
- Loaders: from path (training, tournaments, benchmarks) and from stream plus
  metadata stream. The stream loader keeps the "build Mars.Server with TorchSharp"
  option open and is covered by the existing `NetModelTests`.
- The device choice (`cuda.is_available() ? CUDA : CPU`) stays a TorchSharp-only
  concern.

#### ONNX backend

- One `InferenceSession` per modus, created from a file path or from model bytes
  (embedded resource).
- Session options: `GraphOptimizationLevel.ORT_ENABLE_ALL`, sequential execution,
  `IntraOpNumThreads` from `OnnxInferenceOptions`, `InterOpNumThreads = 1`,
  `session.intra_op.allow_spinning = 0`. Per-session thread pools are enough with
  the production value of 1; consider a global ORT thread pool only if more than
  one intra-op thread is ever used in production.
- Avoid per-call allocations: reuse input/output buffers and create `OrtValue`
  views over them for each `Run`. Check with the existing allocation metrics.
- Validation at load (throw `InvalidDataException`):
  - required custom metadata is present and parses as `NetModelMetadata`;
  - the metadata `Modus` matches the requested modus;
  - input `features` is float32 `[batch, FeatureCount]`;
  - output `outcomes` is float32 `[batch, Metadata.OutputCount]`.
- `NetModelMetadata.Validate` (currently `internal`) is needed by both backends.
  Make it public with XML documentation instead of adding `InternalsVisibleTo`
  entries.

#### ONNX model contract

| Item | Value |
|---|---|
| Input | `features`, float32, `[batch, F]`, dynamic batch axis; F = 216 (Backgammon, Portes, Tavla, Fevga), 266 (Plakoto) |
| Output | `outcomes`, float32, always rank 2 `[batch, O]`; O = `NetModelMetadata.OutputCount` (5, 3, or 1 for legacy A Fevga/Plakoto), same physical head order as the TorchSharp `forward` |
| Output semantics | the output mode math (`MonotonicCumulative` hierarchy or independent sigmoid) is part of the graph. Canonicalization to five values stays in C# (`GameOutcomeModel.ToCanonical`) |
| Opset | pinned in the converter; must be supported by the pinned C# ONNX Runtime version |
| `metadata_props` | `gammonx.net_metadata`: the sidecar JSON unchanged; `gammonx.source_sha256`: SHA-256 (hex) of the source `.dat` |

Embedding the metadata in the model removes the `.meta.json` sidecar from
Mars.Server at runtime, and `gammonx.source_sha256` makes a stale `.onnx` after
retraining detectable.

#### Model files

Per modus in
[`GammonX.Mars.Server/NeuralNets/{modus}/`](../../src/GammonX/GammonX.Mars.Server/NeuralNets/):

| File | Role | Embedded |
|---|---|---|
| `training_net.dat` | TorchSharp weights, source of truth from training | no (was yes) |
| `training_net.dat.meta.json` | sidecar metadata | no (was yes) |
| `training_net.onnx` | production model, generated by the converter | yes |
| `training_net.parity.json` | parity fixture, generated by the converter | no |
| `README.md` | model lineage | no |

Test projects link these files as content. Replace the per-file link lists with
wildcard items, as
[GammonX.Server.Performance.csproj](../../src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj)
already does.

### Python converter

Location: `scripts/mars-onnx-export/`. It is outside every `.csproj` directory,
so a local `.venv` is never picked up by MSBuild globs. Add `.venv/` to
[.gitignore](../../.gitignore).

| File | Purpose |
|---|---|
| `export_onnx.py` | command-line entry point |
| `torchsharp_format.py` | reader for the TorchSharp state-dict format |
| `nets.py` | PyTorch mirrors of `DefaultNet`, `FevgaNet`, `PlakotoNet` |
| `requirements.txt` | exact pins for `torch` (CPU wheel), `onnx`, `onnxruntime` (same version as the C# package), `numpy` |
| `README.md` | setup, commands, model promotion workflow |

Usage:

```powershell
python scripts/mars-onnx-export/export_onnx.py --models-dir src/GammonX/GammonX.Mars.Server/NeuralNets
python scripts/mars-onnx-export/export_onnx.py --model src/GammonX/GammonX.Mars.Server/NeuralNets/Backgammon/training_net.dat
```

The converter writes `training_net.onnx` and `training_net.parity.json` next to
each `.dat`. Steps:

1. **Read the sidecar.** Require `FormatVersion` 2. All five production models are
   version 2, and older models must be re-saved by the training app first. Read
   `Modus`, `Architecture` and `OutputMode`. Derive the layer sizes from the
   `InitializeModelArchitecture` tables of the three C# nets and the output width
   from `NetModelMetadata.OutputCount`. Reject the combinations the C# validation
   rejects, such as a single-head model with cumulative output.
2. **Read the weights.** The `.dat` layout observed in the current files: an
   LEB128 entry count, then per entry:
   - the name as a .NET `BinaryWriter` string (7-bit length prefix, UTF-8);
   - the dtype as LEB128 (6 = float32);
   - the rank as LEB128, then each dimension as LEB128;
   - the raw little-endian data.

   Example: `_fc1.weight`, float32, `[384, 216]`. Expect exactly the 8 float32
   entries `_fc{1..4}.weight` / `_fc{1..4}.bias` with the expected shapes; fail on
   anything else. Confirm the layout against TorchSharp's `Module.save` while
   implementing.
3. **Build the mirror.** Construct the PyTorch mirror using the same attribute
   names (`_fc1` … `_fc4`), run `load_state_dict(strict=True)`, then `eval()`.
   Dropout (p = 0) is omitted because it is the identity in eval mode.
4. **Fix the output rank.** Wrap the module so the output is always rank 2. The
   legacy single-head `squeeze(-1)` is reshaped back to `[batch, 1]`.
5. **Export.** Call `torch.onnx.export` with the contract above, a pinned opset, an
   explicit exporter mode (the `dynamo` argument) and constant folding.
6. **Add metadata.** Write `metadata_props` and save the model.
7. **Verify.** Run `onnx.checker.check_model`. Then run ONNX Runtime (Python)
   against PyTorch on the parity inputs and on batches of 1 and 32 rows; require a
   maximum absolute difference ≤ 1e-5.
8. **Write the parity fixture.** The JSON contains `sourceSha256`, `modus`,
   `featureCount`, `outputCount`, 16 input rows (fixed seed, uniform [0, 1),
   including one all-zero row) and the PyTorch outputs.

Model promotion workflow, documented in the converter README and linked from the
[training README](../../src/GammonX/GammonX.Mars.Training/README.md):

1. Copy the promoted `.dat` and `.dat.meta.json` into `NeuralNets/{modus}/`.
2. Run the converter.
3. Run the TorchSharp and ONNX parity tests.
4. Update the modus `README.md`.

The `.onnx` files are committed like the `.dat` files today; the Docker build
does not run Python.

### Implementation phases

Each phase leaves the solution building with the fast test suite green.

#### Phase 0 – Remove unused packages (done)

- Remove `Microsoft.ML` and `Microsoft.ML.TorchSharp` from
  [GammonX.Mars.NN.csproj](../../src/GammonX/GammonX.Mars.NN/GammonX.Mars.NN.csproj).
  No source file uses a `Microsoft.ML` namespace.
- Remove `Microsoft.Bcl.Memory` (no usage found; its types are part of .NET 10).
- Remove `MicrosoftMlVersion`, `MicrosoftMlTorchSharpVersion` and
  `MicrosoftBclMemoryVersion` from
  [Directory.Build.props](../../src/GammonX/Directory.Build.props).
- Check every remaining package reference in the Mars projects and in
  `GammonX.Server.Performance` for usage. Other projects are out of scope.
- **Done when:** the solution builds and the Mars test projects pass.
- **Result:**
  - The three packages and their `Directory.Build.props` versions are removed.
    No Mars project resolves them any more.
  - All remaining package and project references in the Mars projects and
    `GammonX.Server.Performance` are used. `Serilog.AspNetCore` in
    `GammonX.Mars.NN` stays until phase 2 replaces it.
  - The solution builds without warnings.
  - Mars test projects: `GammonX.Mars.NN.Tests` 1,345 passed (5 skipped by
    existing `Skip` attributes), `GammonX.Mars.Server.Tests` 43 passed,
    `GammonX.Mars.Training.Tests` 144 passed.
  - `Newtonsoft.Json`: `Microsoft.ML` used to bring 13.0.3 into
    `GammonX.Mars.NN.Tests` and `GammonX.Mars.Server.Tests`, which use it without
    declaring it. They now get the same 13.0.3 through `Microsoft.NET.Test.Sdk`
    (test host). An explicit reference with `$(NewtonsoftVersion)` (13.0.1)
    fails with NU1605 (package downgrade), so none was added.

#### Phase 1 – Introduce the inference seam (no behavior change)

- Add `INetInferenceBackend` and implement `TorchSharpInferenceBackend`, still
  inside `GammonX.Mars.NN`.
- Refactor `BatchedNeuralEvalService` to the backend, as described under
  [Inference seam](#inference-seam).
- Remove `BatchedNeuralEvalService.Load`/`LoadEmbedded`, its `Device` and
  `INetModel` dependencies, its Serilog usage, and the test-only `ReuseCPUTensor`
  switch. CPU input tensor reuse becomes always-on inside the TorchSharp backend.
- Move embedded-resource loading into `GammonX.Mars.Server`: the resource name
  `GammonX.Mars.Server.NeuralNets.{modus}.training_net.*` belongs to that
  assembly. Keep the current fallback: log a warning and register no neural
  service when a model is missing. Replace the five copy-paste blocks in
  [Program.cs](../../src/GammonX/GammonX.Mars.Server/Program.cs) with one loop.
- Remove `NeuralEvalService` together with its global `InferLock`. It has no
  production caller; only tests use it.
  `BatchedNeuralEvalService` already runs one worker per model without that lock,
  as in production today.
- Adapt the call sites in [Training Program.cs](../../src/GammonX/GammonX.Mars.Training/Program.cs),
  [TournamentRunner.cs](../../src/GammonX/GammonX.Mars.Training/Tournament/TournamentRunner.cs),
  the benchmarks and the tests to the backend factory.
- **Done when:** the Mars test projects pass, and `nn eval --board 3` gives the
  same move and timings within noise of a run before the change.

#### Phase 2 – Split out `GammonX.Mars.NN.TorchSharp`

- Create `GammonX.Mars.NN.TorchSharp` and `GammonX.Mars.NN.TorchSharp.Tests`, and
  add both to [GammonX.sln](../../src/GammonX/GammonX.sln) in the `Mars` folder.
- Move `Nets/INetModel.cs` (except the `NetArchitecture` enum, which goes to its
  own file in the base), `NetModel`, `DefaultNet`, `FevgaNet`, `PlakotoNet`,
  `NetModelFactory` and `TorchSharpInferenceBackend`. Keep the commented
  `TorchSharp-cuda-windows` training hint in the new `.csproj`.
- `GammonX.Mars.NN` drops `TorchSharp-cpu` and `Serilog.AspNetCore`. It adds
  `Microsoft.Extensions.Hosting.Abstractions` (for `IHostedService`) and
  `Microsoft.Extensions.DependencyInjection.Abstractions`, with versions in
  `Directory.Build.props`.
- Point `GammonX.Mars.Training`, `GammonX.Server.Performance` and, for now,
  `GammonX.Mars.Server` at the TorchSharp project. Update `InternalsVisibleTo`
  entries where internals are still needed.
- **Done when:** `GammonX.Mars.NN` has no TorchSharp reference, the solution
  builds and the fast test suite passes.

#### Phase 3 – Python converter and model artifacts

- Implement `scripts/mars-onnx-export/` as described under
  [Python converter](#python-converter).
- Generate `training_net.onnx` and `training_net.parity.json` for all five modi.
- Add a TorchSharp parity test: load each `.dat` with the TorchSharp backend,
  check the `.dat` SHA-256 against the fixture's `sourceSha256`, and compare the
  outputs with the fixture (≤ 1e-5). This proves that the Python mirror and
  reader match the C# nets.
- **Done when:** the converter verifies all five models and the TorchSharp parity
  test passes.

#### Phase 4 – `GammonX.Mars.NN.Onnx`

- Create `GammonX.Mars.NN.Onnx` and `GammonX.Mars.NN.Onnx.Tests`, and add them to
  the solution. Add `MicrosoftMlOnnxRuntimeVersion` to `Directory.Build.props`
  (latest stable that supports the pinned opset; same version as the Python
  `onnxruntime` pin).
- Implement `OnnxInferenceBackend`, `OnnxInferenceOptions` and the factory, as
  described under [ONNX backend](#onnx-backend).
- Tests:
  - an ONNX parity test (each `.onnx` against its fixture, ≤ 1e-5, and
    `gammonx.source_sha256` equal to the fixture's `sourceSha256`);
  - load-validation tests (wrong modus, missing metadata, feature count mismatch);
  - batch sizes 1 and 32.
- **Done when:** the ONNX tests pass. Transitively, TorchSharp and ONNX outputs
  agree within 2 × 1e-5 for every embedded model.

#### Phase 5 – Performance baseline and decision gate

- `GammonX.Server.Performance` references both backends. Add
  `--backend torchsharp|onnx` to the `nn` commands.
- Replace the TorchSharp-specific output lines (`TorchThreads=…`,
  `TorchInteropThreads=…`) with backend-neutral lines:
  `Backend=…; IntraOpThreads=…; InterOpThreads=…`. Adapt
  [CpuTuningStudy](../../src/GammonX/GammonX.Server.Performance/NN/CpuTuningStudy.cs)
  parsing. Keep worker thread verification for TorchSharp only (ONNX Runtime has
  no per-thread query). Make the allocation note runtime-neutral.
- Add `nn compare-backends`: run the same fixtures through both backends and
  report the maximum absolute output difference and whether both pick the same
  move per board and level.
- Measure with production settings (`OMP_NUM_THREADS=1`, `MKL_NUM_THREADS=1`):
  - Boards 1–3 at Expert (2-ply) and Hard: wall time, CPU time, allocations,
    `Forward` time per pass, and the `MEMORY` lines.
  - Mars image size before and after (`docker image ls`).
- Record the results in a new `docs/performance-inference-runtime.md`, following
  [performance-cache-type.md](../performance-cache-type.md).
- **Gate before phase 6:** the outputs match within tolerance, both backends pick
  the same moves on all fixtures (or every difference is a documented near-tie),
  and ONNX Runtime 2-ply wall time and CPU time are not worse than TorchSharp. If
  the timing criterion fails, stop and decide whether the smaller image alone
  justifies the switch.

#### Phase 6 – Switch Mars.Server to ONNX Runtime

- Swap the Mars.Server reference to `GammonX.Mars.NN.Onnx`.
- Embed only `NeuralNets/*/training_net.onnx`; stop embedding `.dat` and
  `.dat.meta.json`.
- Replace `TorchSharpRuntime.cs` with an `InferenceRuntime` class:
  - Intra-op threads come from `MKL_NUM_THREADS`, then `OMP_NUM_THREADS`, then 1,
    with the same validation as today.
  - `TORCH_INTEROP_THREADS` is no longer read.
  - Keep a one-time initialization, because tests start several hosts.
  - Keep the startup log line with the effective thread counts.
- Adapt `GammonX.Mars.Server.Tests`: no TorchSharp usage; link `.onnx` instead of
  `.dat`.
- [Dockerfile](../../src/GammonX/Dockerfile): change the comments from "TorchSharp
  requires a glibc-based image" to the ONNX Runtime reason. Keep `curl`, the
  `OMP_NUM_THREADS`/`MKL_NUM_THREADS` `ENV`, the port, the health check, the user
  and the `-r linux-x64` publish.
- [push-images.sh](../../scripts/push-images.sh): keep `linux/amd64` and update
  the comment (the infra platform is the reason now, not libtorch).
- **Done when:**
  - `docker compose up -d mars-service --build` turns healthy and the eval
    endpoints answer;
  - the published image contains no libtorch files;
  - the image is built for `linux/amd64`;
  - `GammonX.Mars.Server.Tests` passes;
  - the `Server` area of `GammonX.Integration.Tests` passes against the new
    container (on demand, needs Docker).

#### Phase 7 – Documentation and cleanup

- Search code, tests, scripts and docs for leftovers: `TorchSharp` in Mars.Server
  and the base library, `NeuralEvalService`, `ReuseCPUTensor`,
  `GAMMONX_PERF_REUSE_INPUT`, `TORCH_INTEROP_THREADS`, `LoadEmbedded`.
- Update the documents listed under
  [Documentation updates](#documentation-updates), add the `CHANGELOG.md` entry,
  and move "mars server onnx runtime" out of [TODO.md](TODO.md).

### Test plan

Placement follows [Test architecture](../../AGENTS.md#test-architecture). No test
project references another test project; shared helpers such as `MockBoards` and
`MockRequests` are linked as source from `GammonX.Mars.NN.Tests`.

| Current test | Target |
|---|---|
| `Features/*`, `Models/*`, `MatchEquityCalculatorTests`, `EvalScoreCalculatorTests`, `FeatureVector*` (layout, count encoding), `FeatureBufferTests`, `TwoPlySearchEvaluatorTests*`, `SearchCancellationTests` | stay in `GammonX.Mars.NN.Tests` |
| `BatchedNeuralEvalServiceTests` (+ `.Cancellation`) | stay; use a fake `INetInferenceBackend` in `Stubs/` instead of `Mock<INetModel>` and tensors. Remove the `ReuseCPUTensor` variants; the tensor storage test moves to the TorchSharp backend tests |
| `NeuralEvalServiceCancellationTests` | removed with `NeuralEvalService` |
| `BatchEvaluationTests` | serial-vs-batched comparisons use single-row against multi-row calls of `BatchedNeuralEvalService`. Fake-backend cases stay; real-model cases move to `GammonX.Mars.NN.Onnx.Tests` |
| Real-model cases in `DefaultFeatureEvalServiceTests`, `CandidateWindowTests`, `SelfPlayRunnerTests` | `GammonX.Mars.NN.Onnx.Tests` (production runtime), same class names under `Services/` |
| `Nets/DefaultNetTests`, `Nets/NetModelTests`, the random-net part of `FeatureVectorSymmetryTests` | `GammonX.Mars.NN.TorchSharp.Tests/Nets/` and `Services/` |
| `EvalControllerTests` | stays in `GammonX.Mars.Server.Tests`, without TorchSharp |
| `GammonX.Mars.Training.Tests` | unchanged apart from namespace updates |
| new | TorchSharp parity, ONNX parity, ONNX load validation, fake backend |

The current real-model tests don't assert exact floating-point values, so the
small numeric differences between MLAS and libtorch shouldn't break them. If a
test turns out to depend on a near-tie, give it a tolerance instead of pinning
the backend.

Commands:

```powershell
dotnet build src/GammonX/GammonX.sln
dotnet test src/GammonX/GammonX.Mars.NN.Tests/GammonX.Mars.NN.Tests.csproj
dotnet test src/GammonX/GammonX.Mars.NN.TorchSharp.Tests/GammonX.Mars.NN.TorchSharp.Tests.csproj
dotnet test src/GammonX/GammonX.Mars.NN.Onnx.Tests/GammonX.Mars.NN.Onnx.Tests.csproj
dotnet test src/GammonX/GammonX.Mars.Server.Tests/GammonX.Mars.Server.Tests.csproj
dotnet test src/GammonX/GammonX.Mars.Training.Tests/GammonX.Mars.Training.Tests.csproj
dotnet test src/GammonX/GammonX.sln --filter "FullyQualifiedName!~GammonX.Integration.Tests"
```

### Documentation updates

- [README.md](../../README.md): the Mars section says "Inference runs via
  TorchSharp". Change it to ONNX Runtime in Mars.Server and TorchSharp in the
  training app, list the two new projects, and link the converter README.
- [AGENTS.md](../../AGENTS.md): add the two new assemblies to the solution
  overview, and add `performance-inference-runtime.md` and the converter README
  to the documentation list.
- [Training README](../../src/GammonX/GammonX.Mars.Training/README.md): the model
  metadata section says to embed `.dat` with its sidecar. Change it to: embed the
  converted `.onnx`, and link the promotion workflow.
- [Performance README](../../src/GammonX/GammonX.Server.Performance/README.md):
  describe the `--backend` option and `compare-backends`, and link the new
  baseline doc.
- `scripts/mars-onnx-export/README.md` (new) and
  `docs/performance-inference-runtime.md` (new).
- Dockerfile and push-images.sh comments (phase 6).

### Risks and mitigations

| Risk | Mitigation |
|---|---|
| The Python mirror nets drift from the C# nets when an architecture changes | the TorchSharp parity test fails as soon as a fixture no longer matches the C# forward pass |
| A stale `.onnx` after retraining | `gammonx.source_sha256` is checked against the fixture, and the fixture against the `.dat` |
| Exporter or opset behavior changes between torch versions | exact pins in `requirements.txt`, explicit exporter mode and opset, built-in verification in the converter |
| Numeric differences flip near-tie move decisions | tolerance-based tests; `compare-backends` reports decision agreement; gate in phase 5 |
| ONNX Runtime is not faster at batch ≈ 23 with one thread | phase 5 gate before any production switch; the image size gain is measured separately |
| ONNX Runtime creates unexpected threads or busy-spins | explicit session options (sequential, one inter-op thread, spinning off) |
| Thread environment variables set in the ECS task definition | the same variable names and defaults are kept (see open items) |
| `TorchSharp` name shadowing inside `GammonX.Mars.NN.TorchSharp.*` | file-level `using static`, or `global::` |

### Open items

- Before phase 6, check in gammonx-iaas (read-only) which environment variables
  the Mars task definition sets. The plan assumes, at most, the thread variables
  with value 1. Any other value keeps its meaning for intra-op threads;
  `TORCH_INTEROP_THREADS` is ignored.
