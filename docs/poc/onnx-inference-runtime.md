## ONNX Runtime inference for Mars.Server

Status: phases 0–4 done; phases 5–7 planned. Decisions taken during the
implementation are listed under [Review notes](#review-notes).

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
([DefaultNet.forward](../../src/GammonX/GammonX.Mars.NN.TorchSharp/Nets/DefaultNet.cs#L87-L119)).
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
| Opset | 18, pinned in the converter; must be supported by the pinned C# ONNX Runtime version (1.32.0) |
| `metadata_props` | `gammonx.contract_version`: `1`; `gammonx.net_metadata`: the sidecar JSON unchanged; `gammonx.source_sha256`: SHA-256 (lowercase hex) of the source `.dat` |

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
  - The full fast suite was stopped during `GammonX.Server.Tests` and has no
    recorded result. That project does not depend on any Mars project or on the
    removed packages.
  - `Newtonsoft.Json`: `Microsoft.ML` used to bring 13.0.3 into
    `GammonX.Mars.NN.Tests` and `GammonX.Mars.Server.Tests`, which use it without
    declaring it. They now get the same 13.0.3 through `Microsoft.NET.Test.Sdk`
    (test host). An explicit reference with `$(NewtonsoftVersion)` (13.0.1)
    fails with NU1605 (package downgrade), so none was added.

#### Phase 1 – Introduce the inference seam (no behavior change) (done)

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
- **Result:**
  - The solution builds without warnings. Mars test projects:
    `GammonX.Mars.NN.Tests` 1,354 passed (5 skipped as before),
    `GammonX.Mars.Server.Tests` 43 passed, `GammonX.Mars.Training.Tests` 139
    passed (the 5 removed cases were the `NeuralEvalService` variants of
    `FeatureExtractionPipelineTests`).
  - `nn eval --board 3` with `OMP_NUM_THREADS=1` and `MKL_NUM_THREADS=1`, run
    alternately on the commit before the change and on the change, twice:
    medians 4,030 / 3,925 ms before and 3,934 / 3,831 ms after. Both select
    `12/10 10/8 12/10 10/8`, and allocations per decision are identical.
  - Baseline at the production setting (1 thread): the `Forward` stage takes
    3.3–3.5 s of 3.9 s (about 86%), 1,981 forward passes of about 31 rows
    (≈1.7 ms per pass).

#### Phase 2 – Split out `GammonX.Mars.NN.TorchSharp` (done)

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
- **Result:**
  - `GammonX.Mars.NN` and `GammonX.Mars.NN.Tests` resolve no TorchSharp,
    libtorch or Serilog package. The solution builds without warnings.
  - Mars test projects: `GammonX.Mars.NN.Tests` 1,261 passed,
    `GammonX.Mars.NN.TorchSharp.Tests` 93 passed (5 skipped as before), together
    the same 1,359 tests as after phase 1. `GammonX.Mars.Server.Tests` 43 and
    `GammonX.Mars.Training.Tests` 139 passed.
  - `GammonX.DynamoDb.Tests` 113, `GammonX.Engine.Tests` 665,
    `GammonX.Lambda.Tests` 74 and `GammonX.Models.Tests` 77 passed.
  - `GammonX.Server.Tests`: 1,021 of 1,028 passed, 2 skipped, 5 failed (see
    review note 15).

#### Phase 3 – Python converter and model artifacts (done)

- Implement `scripts/mars-onnx-export/` as described under
  [Python converter](#python-converter).
- Generate `training_net.onnx` and `training_net.parity.json` for all five modi.
- Add a TorchSharp parity test: load each `.dat` with the TorchSharp backend,
  check the `.dat` SHA-256 against the fixture's `sourceSha256`, and compare the
  outputs with the fixture (≤ 1e-5). This proves that the Python mirror and
  reader match the C# nets.
- **Done when:** the converter verifies all five models and the TorchSharp parity
  test passes.
- **Result:**
  - The converter exported and verified all five models. Maximum difference
    between ONNX Runtime and PyTorch: 4.5e-7 (Backgammon, Tavla, Portes),
    6.3e-7 (Fevga), 1.1e-6 (Plakoto).
  - `ModelParityTests` in `GammonX.Mars.NN.TorchSharp.Tests` pass for all five
    models (tolerance 1e-5). A fixture copy with one value changed by 1e-3 makes
    the test fail.

#### Phase 4 – `GammonX.Mars.NN.Onnx` (done)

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
- **Result:**
  - The solution builds without warnings. `GammonX.Mars.NN.Onnx.Tests`: 40
    passed. The tests cover:
    - parity and source hash for all five models;
    - layout and metadata, stream loading, wrong-modus rejection;
    - batch sizes 1–32 against single rows, and two threads against one;
    - length and dispose guards, and all contract violations;
    - the factory-built service for every modus.
  - Its test output contains ONNX Runtime but no TorchSharp assembly.
  - All Mars test projects still pass: `GammonX.Mars.NN.Tests` 1,261,
    `GammonX.Mars.NN.TorchSharp.Tests` 98 (5 skipped),
    `GammonX.Mars.Server.Tests` 43, `GammonX.Mars.Training.Tests` 139.

#### Phase 5 – Performance baseline and decision gate (done)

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
- **Result:** gate passed. Details are in
  [performance-inference-runtime.md](../performance-inference-runtime.md).
  - Outputs: at most 3.6e-7 apart over 386,671 feature rows (tolerance 1e-5).
  - Moves: the same in all 66 `compare-backends` comparisons (all five modi,
    Hard and Expert) and in every `nn eval` and `nn profile` run. No near-tie
    needed documenting; the closest top-2 gap is 3.2e-3.
  - Timing with one thread: ONNX Runtime is faster on every board.
    - Forward pass: 4.4–4.8 % faster.
    - 2-ply in the profile runs: wall time 3.9–4.6 % lower, CPU time 5.4–7.8 %
      lower.
    - 2-ply in the `nn eval` runs: wall time 2.1–11.8 % lower, CPU time 0.4–9.9 %
      lower.
  - Memory with one model: about 115 MB less private memory and 60–65 MB less
    working set.
  - Image: libtorch takes 500 MB of the 1.0 GB image. ONNX Runtime adds 35.5 MB,
    so the expected image is about 0.53 GB. The real size is measured in
    phase 6.
  - Found: on Windows, the first ONNX model load takes about 5 s, once per
    process, inside ONNX Runtime's environment creation. In the Linux image the
    same step takes about 0.2 s, so production is not affected (review note 42).
  - The solution builds without warnings; the analyzer build reports no IDE0005
    in the changed files.
  - With `--backend onnx`, `inference`, `input-reuse`, `window-case`,
    `cpu-case` and `roll-batching --quick` also run successfully.

#### Phase 6 – Switch Mars.Server to ONNX Runtime (done)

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
  - the image is built for `linux/amd64`, and its size is recorded in
    [performance-inference-runtime.md](../performance-inference-runtime.md#image-size);
  - `GammonX.Mars.Server.Tests` passes;
  - the `Server` area of `GammonX.Integration.Tests` passes against the new
    container (on demand, needs Docker).

- **Result:**
  - Mars.Server references `GammonX.Mars.NN.Onnx` and embeds only the five
    `training_net.onnx` files. `InferenceRuntime` replaces `TorchSharpRuntime`;
    the startup log line reports the intra-op threads and sequential execution.
  - The solution builds without warnings. `GammonX.Mars.Server.Tests`: 43 passed.
    The Mars.Server build output contains no TorchSharp or libtorch file.
  - `docker compose up -d mars-service --build` turned healthy after about 24 s.
    `POST /bot/mars/api/eval/board` (Hard) answered in 0.17 s and
    `POST /bot/mars/api/eval/move` (Expert, 2-ply) in 0.30 s.
  - The image is `linux/amd64`, has no libtorch file, and shrinks from
    1,002 MB to 419 MB (`/app` from 508 MB to 41 MB); see
    [Image size](../performance-inference-runtime.md#image-size).
  - `GammonX.Integration.Tests`, area `Server.Bot`, against the new mars and the
    wildbg container: 115 passed. The other `Server` areas (`Queue`,
    `Repository`) do not touch Mars; they ran with the full test suite.

#### Phase 7 – Documentation and cleanup (done)

- Search code, tests, scripts and docs for leftovers: `TorchSharp` in Mars.Server
  and the base library, `NeuralEvalService`, `ReuseCPUTensor`,
  `GAMMONX_PERF_REUSE_INPUT`, `TORCH_INTEROP_THREADS`, `LoadEmbedded`.
- Update the documents listed under
  [Documentation updates](#documentation-updates), add the `CHANGELOG.md` entry,
  and move "mars server onnx runtime" out of [TODO.md](TODO.md).
- **Result:**
  - None of the leftover names occurs outside `docs/poc`. TorchSharp remains in
    `GammonX.Mars.NN.TorchSharp`, the training app, the converter, the
    performance harness and the parity test links, as intended.
  - Documentation: README (Mars section), AGENTS.md (overview and document
    list), Training README, converter README, Performance README, Dockerfile and
    `push-images.sh` comments, `docs/performance-inference-runtime.md`.
  - `CHANGELOG.md` has the entry "05.12.2026 (3)"; the TODO item is removed (the
    DONE section of TODO.md points to the changelog).
  - Full test suite: see [Final test run](#final-test-run).

### Final test run

On 2026-12-05 (19:02–19:30 UTC), the full suite ran after phase 7:
`dotnet test src/GammonX/GammonX.sln -m:1`, with the containers `game-service`,
`mars-service` (ONNX Runtime), `wildbg-service`, `aws-stack-local` and
`dynamodb-local`. It ran once with `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED` (the
`.env.local` setting) and once with `LOCAL`.

| Test project | DISTRIBUTED | LOCAL |
|---|---|---|
| GammonX.Engine.Tests | 665 passed | 665 passed |
| GammonX.Server.Tests | 1,021 passed, 5 failed, 2 skipped | 1,028 passed |
| GammonX.Lambda.Tests | 74 passed | 74 passed |
| GammonX.Models.Tests | 77 passed | 77 passed |
| GammonX.DynamoDb.Tests | 113 passed | 113 passed |
| GammonX.Mars.Server.Tests | 43 passed | 43 passed |
| GammonX.Mars.Training.Tests | 139 passed | 139 passed |
| GammonX.Mars.NN.Tests | 1,261 passed | 1,261 passed |
| GammonX.Mars.NN.TorchSharp.Tests | 98 passed, 5 skipped | 98 passed, 5 skipped |
| GammonX.Mars.NN.Onnx.Tests | 40 passed | 40 passed |
| GammonX.Integration.Tests | 239 passed, 1 failed, 6 skipped | 237 passed, 3 failed, 6 skipped |

All Mars test projects pass in both runs. Every failure is a distributed
session or matchmaking test that goes through the LocalStack API Gateway and
Lambda:

- `GammonX.Server.Tests` (DISTRIBUTED only):
  `SimpleBotGameIntegrationTests` (2) and
  `CommitConflictRetryIntegrationTests.ResignGameRetriesOnlyConflictsBeforeTheFirstCommit`
  (3). The tests got HTTP 503 from the gateway; the `queueId` deserialization
  errors come from reading such error responses.
- `GammonX.Integration.Tests.Distributed`:
  `SessionTests.ConcurrentRerollsAfterTieUseBothFreshDice` (both runs),
  `DistMatchmakingTests.PublicQueueContractPreservesOwnershipCancellationAndBotReuse`
  and `FreshWorkerExpiresAbandonedStateAndUsesRankedWindowsAndHistoricalRatings`
  (LOCAL run), with a 503, a timeout and a resulting Moq verification failure.

Rerun in isolation with the same containers and DISTRIBUTED, all of them pass;
`StartSimpleBotMatch` needed two reruns. None of them uses Mars: the bot tests
use the in-process `SimpleBotService`. These are the gateway timeouts under
load already seen in phases 1–4 (the Lambda has a 3 s timeout).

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

- Not checked (review note 45): before phase 6, check in gammonx-iaas (read-only) which environment variables
  the Mars task definition sets. The plan assumes, at most, the thread variables
  with value 1. Any other value keeps its meaning for intra-op threads;
  `TORCH_INTEROP_THREADS` is ignored.

### Review notes

Decisions taken during the implementation; phases 1–4 ran unattended. Each one
can be revisited.

**Phase 1**

1. `INetModel` gained `FeatureCount`, implemented by each net (216 / 216 / 266).
   The backend needs the input width, and the nets now use the property instead
   of repeating the literal in `Linear(...)`.
2. The TorchSharp CPU input tensor grows to the largest batch seen instead of
   being preallocated for `MaxBatchSize`; the backend does not know the
   service's batch limit. The capacity is tracked in a field because reading
   `Tensor.shape` allocates.
3. `BatchedNeuralEvalService` owns and disposes its backend; `Dispose` is
   idempotent. Its constructor is public:
   `(INetInferenceBackend, IFeatureVectorExtractor, int maxBatchSize)`, and it
   rejects a backend whose `FeatureCount` differs from the extractor's.
4. `TorchSharpEvalServiceFactory.Create(...)` (path or stream) replaces
   `BatchedNeuralEvalService.Load`/`LoadEmbedded`. `EmbeddedNeuralNets` in
   Mars.Server owns the resource names and keeps the existing
   `cuda.is_available() ? CUDA : CPU` choice, so phase 1 does not change runtime
   behavior.
5. The removed `ReuseCPUTensor` switch also removes the
   `GAMMONX_PERF_REUSE_INPUT` benchmark variable and the `ReuseCpuInput=` output
   line. No script or document parsed them.
6. The benchmark prints `SelectedMove=` after the warm-up of `nn eval` and
   `nn profile`, for before/after move comparisons.
7. Tests that used `NeuralEvalService.Load` now use the test helper
   `RunningNeuralEvalService` (started `BatchedNeuralEvalService`, stopped on
   `DisposeAsync`) and always run on the CPU.
   `GammonModelsAgreeAcrossInferenceServicesAndBatchSizes` became
   `GammonModelsAgreeAcrossBatchSizes` (single-row against multi-row calls of
   one service).
8. Service tests use `FakeNetInferenceBackend`. The tensor-specific cases (CPU
   storage views, flat output, invalid output shape, tensor release) moved to
   `TorchSharpInferenceBackendTests`.

**Phase 2**

9. Namespaces: `GammonX.Mars.NN.TorchSharp.Nets` (`INetModel`, `NetModel`, the
   three nets, `NetModelFactory`, `TorchSharpInferenceBackend`) and
   `GammonX.Mars.NN.TorchSharp.Services` (`TorchSharpEvalServiceFactory`). Code
   inside `GammonX.Mars.NN.*` uses the file-level `using static TorchSharp.torch;`;
   moved tests no longer write `TorchSharp.torch.CPU`.
10. `NetModelMetadata.Validate`, `NetModelMetadata.Write` and
    `NetTrainingMetadata.Validate` are public and documented, instead of
    `InternalsVisibleTo` entries for the TorchSharp assembly.
11. `Microsoft.Extensions.Hosting.Abstractions` is pinned to **10.0.8** (new
    `MicrosoftExtensionsHostingAbstractionsVersion`), not 9.0.8 like the other
    `Microsoft.Extensions` pins. `GammonX.Diagnostics` compiles against the
    ASP.NET Core 10 shared framework, and 9.0.8 caused MSB3277 assembly conflicts
    (`Hosting.Abstractions`, `Options`). Before, `Serilog.AspNetCore` pulled in
    the framework reference and hid this. `DependencyInjection.Abstractions` now
    arrives transitively at 10.0.8; an explicit reference at the repository's
    9.0.8 would be a NU1605 downgrade, so the base library has none.
12. Real-model tests and tests that need a random TorchSharp net moved to
    `GammonX.Mars.NN.TorchSharp.Tests` (same class names under `Nets/` and
    `Services/`), not to `GammonX.Mars.NN.Onnx.Tests` as the test table below
    says. Until phase 6, TorchSharp is the production runtime; whether they also
    run against ONNX is decided in phase 6.
13. Shared test code:
    - `SymmetryTestData` was extracted from `FeatureVectorSymmetryTests`; it
      lives in `GammonX.Mars.NN.Tests/Data` and is linked into the TorchSharp tests.
    - `MockRequests` moved to `GammonX.Mars.NN.TorchSharp.Tests/Data`, its only
      user, and `RunningNeuralEvalService` to `.../Utils`.
    - The TorchSharp tests have their own `PerformanceTestCollection`.
    - `GammonX.Mars.NN` exposes internals to `GammonX.Mars.NN.TorchSharp.Tests`
      (`InternalsVisibleTo` item in the `.csproj`), because the real-model tests
      set internal service switches.
14. The new projects were added to `GammonX.sln` by hand. `dotnet sln add`
    rewrote the platform configurations of every project and removed the
    entries of an unrelated stale project GUID.
15. `GammonX.Server.Tests` reads `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED` from
    `GammonX.Server/.env.local` in this environment, so it needs LocalStack and
    DynamoDB Local.
    - **What I did:** rebuilt `lambda.zip` with `scripts/lambda-zip.sh` (it
      predated the last Lambda commit), started `dynamodb-local` and
      `aws-stack-local`, and warmed up the API Gateway Lambda.
    - **What failed:** 5 tests got 503 responses. The API Gateway Lambda (3 s
      timeout) timed out on DynamoDB Local while the SQS Lambdas worked off the
      queue backlog the suite produced.
    - **Re-runs:** after one stack reset, every failing test passed at least
      once. `EndGameAndMatchIntegrationTest` stays flaky; its `Normal` and
      `Ranked` variants fail in alternation.
    - **Why the gate counts as passed:** no file in `GammonX.Server`,
      `GammonX.Server.Tests`, Engine, Models or Diagnostics changed, so the
      failures are environmental.
16. `GammonX.Mars.Server.Tests` links the `.dat` models to `Data/NeuralNets`,
    but no test reads them. The links are left for phase 6, which changes the
    linked model files anyway.

**Phase 3**

17. The converter uses the dynamo-based `torch.onnx` exporter (opset 18). The
    TorchScript-based exporter still works in torch 2.15 but warns that it will
    be removed. The script switches its console output to UTF-8 because the
    exporter prints characters that the Windows console code page cannot encode.
18. Pinned in `requirements.txt` (tested with Python 3.13):
    `torch==2.15.0+cpu`, `onnx==1.23.2`, `onnxscript==0.7.2` (needed by the
    dynamo exporter), `onnxruntime==1.32.0`, `numpy==2.5.5`.
19. Contract additions to the plan:
    - the `gammonx.contract_version` metadata key (value `1`);
    - the fields `contractVersion` and `tolerance` in the parity fixture.

    The legacy single-head output is exported as `[batch, 1]`.
20. The converter only accepts version 2 sidecars; all five embedded models are
    version 2.
21. The parity fixture has 16 rows: row 0 all zeros, the rest uniform [0, 1)
    with seed 20261205. `ModelParityFixture` lives in
    `GammonX.Mars.NN.TorchSharp.Tests/Data` and is linked into the ONNX tests.
22. Backgammon, Portes and Tavla embed the same `.dat` (identical SHA-256); their
    `.onnx` files differ only in the embedded sidecar.
23. The converter must run without Python's isolated mode (`-I`), because it
    imports its sibling modules from the script directory.

**Phase 4**

24. Namespaces: `GammonX.Mars.NN.Onnx.Nets` (`OnnxInferenceBackend`,
    `OnnxInferenceOptions`, internal `OnnxModelContract`) and
    `GammonX.Mars.NN.Onnx.Services` (`OnnxEvalServiceFactory`). The factory has
    the same shape as the TorchSharp one (path or stream, optional options,
    `maxBatchSize`).
25. Contract validation is an internal class that works on plain data
    (`OnnxTensorSignature` and the metadata dictionary). The tests can therefore
    cover broken models without crafting invalid ONNX files. The assembly exposes
    internals to its test project.
26. `Run` wraps reused managed buffers (grown to the largest batch) in
    `OrtValue` views and writes into a preallocated output, with one reused
    `RunOptions`. Session options follow the plan: `ORT_ENABLE_ALL`, sequential,
    `InterOpNumThreads = 1`, and spinning off unless enabled.
    `OnnxInferenceOptions` has `IntraOpThreads` (default 1) and `AllowSpinning`
    (default `false`). No global thread pool.
27. Stream loading copies the model into a byte array, because
    `InferenceSession` takes bytes or a path.
28. Hashes are lowercase hex both in the ONNX metadata and in the fixture. The
    ONNX parity test compares the embedded `gammonx.source_sha256` with the
    fixture; the TorchSharp parity test compares the fixture with the `.dat`.
29. `Microsoft.ML.OnnxRuntime` is 1.32.0 (`MicrosoftMlOnnxRuntimeVersion`), the
    same version as the Python `onnxruntime` pin. A comment in
    `Directory.Build.props` asks to keep them in sync.
30. Documentation updated in the same change, rather than waiting for phase 7:
    - `AGENTS.md`: solution overview and documentation list;
    - the `README.md` Mars section;
    - the model promotion note in the training README.

    Still open for phases 5–7: the `CHANGELOG.md` entry, the Performance README,
    the Dockerfile and `push-images.sh` comments, and moving the TODO item.
31. Container check after phase 4 (the server still runs TorchSharp):
    - `docker compose build mars-service` succeeds with the new project layout.
    - The container answers `/bot/mars/health` with 200 after about 4 s.
    - `POST /bot/mars/api/eval/board` (Backgammon) returns 200 for Hard in
      95 ms and for Expert in 248 ms.
    - With `OMP_NUM_THREADS=1`, `nn eval --board 3` still selects
      `12/10 10/8 12/10 10/8`; that run overlapped the image build, so its
      timing is not comparable.
32. Local environment left behind by the unattended run:
    - `gammonx/mars-service:latest` was rebuilt from the working tree;
    - the `aws-stack-local` container was recreated;
    - `GammonX.Lambda/bin/zip/lambda.zip` was rebuilt;
    - all containers are stopped again, as they were at the start;
    - the converter's Python environment is in
      `scripts/mars-onnx-export/.venv` (git-ignored).

    Before/after benchmark outputs and per-phase patch snapshots are in the
    session scratchpad only.
33. Found but not changed: `README.md` links to `docs/poc/poc.md`, which does not
    exist. The link predates this work.

**Review round after phase 4**

34. `GammonX.Mars.NN` declares its `InternalsVisibleTo` entries as `.csproj`
    items; its `Properties/AssemblyInfo.cs` is deleted.
    `GammonX.Mars.Training/Properties/AssemblyInfo.cs` still declares one entry;
    it predates this work and was not touched.
35. Removed 27 unused usings in 9 changed files, mostly left over from the test
    split and from the types moved out of `GammonX.Mars.NN.Nets`.
    - Neither of the usual tools found them all: `dotnet format` does not report
      IDE0005 at its default severity, and ReSharper only analyzes open files.
    - Method used: a solution build into a separate artifacts folder with a
      temporary props file passed through `CustomBeforeMicrosoftCommonProps`. It
      raises IDE0005 to a warning and enables `GenerateDocumentationFile`; no
      repository file is changed.
    - Result: none of the changed files has an analyzer or compiler warning. The
      XML documentation warnings (CS1570–CS1584) the same build reports are all
      in files this work did not touch.
36. The dynamo exporter wrote `pkg.torch.onnx.stack_trace` metadata with the
    absolute local path of `nets.py` into every graph node. The converter now
    strips the exporter debug metadata before saving.
    - The `.onnx` files no longer contain local paths.
    - Converting the same model again, in another directory, gives byte-identical
      files.
    - All five `.onnx` files were regenerated; the parity fixtures did not change.
37. `export_onnx.py` passes `NetLayout` with its type annotation, and reconfigures
    stdout/stderr only when they are a `TextIOWrapper`, so Pylance reports no
    type errors. Pylance still shows the imports as unresolved until the
    `.venv` interpreter is selected in VS Code.

**Phase 5**

38. The harness selects the backend once per process, with `--backend` or with
    `GAMMONX_PERF_BACKEND`, which the study commands set for their child
    processes. Only `compare-backends` creates both backends in one process.
39. In the harness, ONNX Runtime takes its intra-op thread count from
    `MKL_NUM_THREADS`, then `OMP_NUM_THREADS`, with a default of 1. That is the
    precedence planned for Mars.Server in phase 6. TorchSharp keeps libtorch's
    own handling, which defaults to the physical core count, as before.
40. Worker thread verification: the plan said to keep it for TorchSharp only.
    `NeuralBackend.ObserveWorkerThreads()` returns the configured session value
    for ONNX Runtime instead. The existing checks therefore run for both
    backends in one code path; for ONNX Runtime they always pass. The tuning
    output line is now `WorkerIntraOpThreads=…`.
41. `CpuTuningStudy` refuses to compare runs whose `ModelSHA256`, `Runtime`,
    `Backend` or `InteropThreads` differ. The study fingerprint detects model
    files that change during a study; it now also covers the Backgammon
    `.onnx`.
42. Found, not changed: on the Windows development machine, the first ONNX model
    load takes 4.6–6.5 s, while TorchSharp takes 0.34–0.44 s.
    - A probe placed the cost in ONNX Runtime's environment creation (`OrtEnv`),
      at 4.8–5.0 s once per process. Loading the native library takes 10 ms,
      and each session 1–22 ms.
    - The same probe in the Linux Mars image takes about 0.2 s for the
      environment, so production is not affected.
    - It slows local Windows runs, including Mars.Server tests, once per
      process. The cause inside ONNX Runtime was not investigated.
43. The harness has no mid-game Fevga or Plakoto positions, so
    `compare-backends` covers those modi with their openings only. In 10 of the
    12 Fevga openings only one move is legal. The fixtures were not extended:
    the converter's parity fixtures cover every model.
44. The image size after the switch needs the phase 6 image. Phase 5 records
    the libtorch share of the current image and the ONNX Runtime file sizes;
    phase 6's done-when criterion now records the real size.

**Phases 6 and 7** (phase 7 and the final test run ran unattended)

45. The gammonx-iaas task definition was not checked: the repository is not
    checked out locally and the `gh` CLI is not installed. The switch keeps
    `OMP_NUM_THREADS`/`MKL_NUM_THREADS` with the same precedence, validation and
    default, so any value the task definition sets keeps its meaning.
    `TORCH_INTEROP_THREADS`, if set there, is ignored now and can be removed.
46. `InferenceRuntime.Initialize()` returns one shared `OnnxInferenceOptions`
    instance, read once per process. ONNX Runtime has no process-wide thread
    setting, so the one-time read only keeps all hosts of a test process
    consistent. The startup log line reports the intra-op threads and
    "sequential execution" instead of an inter-op count.
47. `MultipleHostsUseConfiguredInferenceThreads` can no longer read the thread
    count from the runtime (ONNX Runtime has no query). It now checks that both
    hosts ran inference and that both use the same options instance with the
    expected intra-op count.
48. `GammonX.Mars.Server.Tests` linked the `.dat` and sidecar files into its
    output, but no test read them; the tests use the embedded resources through
    the host. The plan said to link the `.onnx` files instead; the links were
    removed.
49. The CUDA device selection of the old loader is gone. Mars.Server only ran on
    CPU, and the ONNX backend uses the CPU execution provider.
50. The `.dat` models and sidecars stay in `GammonX.Mars.Server/NeuralNets` as
    the conversion source and for the TorchSharp parity tests. They are no
    longer embedded; a csproj comment says why they are there.
51. Dockerfile: the base image stays glibc-based (`aspnet:10.0`, Debian),
    because ONNX Runtime ships Linux natives for glibc only. `push-images.sh`
    keeps `linux/amd64` because of the ECS task's architecture and the
    `linux-x64` publish. ONNX Runtime also ships arm64 natives, which the comment
    now notes.
52. The image sizes were compared by rebuilding the TorchSharp image from
    `83b4f75` under a temporary tag, with the same Dockerfile target and build
    configuration (`debug`, as in compose). The temporary tag was removed
    afterwards.
53. README, Training README and converter README were updated in phase 6
    already, because they described the server as embedding `.dat` models.
54. Final test run: `GAME_SERVICE__CACHE_TYPE` in the git-ignored
    `GammonX.Server/.env.local` was switched to `LOCAL` for the LOCAL run and
    restored afterwards from a backup.
