# Inference runtime performance baseline

This baseline compares Mars neural evaluation with the TorchSharp backend
(`training_net.dat`) against the ONNX Runtime backend (`training_net.onnx`,
converted by [`scripts/mars-onnx-export`](../scripts/mars-onnx-export/README.md)).
Both backends run in the same .NET evaluation path
(`BatchedNeuralEvalService`, feature extraction and search). Only the
`INetInferenceBackend` differs. The benchmarks are the `nn` commands of the
[performance harness](../src/GammonX/GammonX.Server.Performance/README.md#neural-benchmarks).

## Summary

- **Same decisions.** Both backends select the same move in all 66
  `compare-backends` comparisons. These cover all five modi, Hard and Expert, and
  386,671 evaluated feature rows. They also select the same move in every
  `nn eval` and `nn profile` run.
  - The largest output difference is 3.6e-7; the largest equity difference of a
    candidate is 6.8e-7.
  - The closest near-tie between the two best candidates is 3.2e-3, more than
    four orders of magnitude above that difference.
- **Faster inference.** With one intra-op thread, as in production, an ONNX
  Runtime forward pass is 4.4–4.8 % faster than TorchSharp on all three boards.
  - The forward pass takes 86–87 % of a 2-ply evaluation. In the profile runs,
    2-ply wall time drops by 3.9–4.6 % and CPU time by 5.4–7.8 %.
  - The `nn eval` runs show a 2.1–11.8 % lower wall time. Board 1 drops more
    than its forward time explains; that is within the variation between
    processes (see [Caveats](#caveats)).
  - 1-ply (Hard) evaluations take a few milliseconds less.
- **Less memory.** With one model loaded, the process needs about 115 MB less
  private memory (44–52 MB instead of 160–165 MB) and 60–65 MB less working
  set.
- **Less managed allocation.** Allocation per 2-ply evaluation drops by 1.6 %,
  because a forward pass allocates 640 bytes instead of about 2,460 bytes.
- **Smaller image.** The Mars image shrinks from 1,002 MB to 419 MB (-58 %).
  The application folder shrinks from 508 MB to 41 MB, because the 500 MB of
  libtorch native libraries are replaced by 35.5 MB of ONNX Runtime.
- **Startup on Windows only.** Loading the first ONNX model takes 4.6–6.5 s on
  the Windows development machine. TorchSharp takes 0.34–0.44 s. The time is
  spent once per process, in ONNX Runtime's environment creation; each
  further session takes milliseconds. In the Linux production base image the
  same step takes about 0.2 s.

## Environment

| Property | Value |
|---|---|
| Recorded | 2026-12-05, benchmarks 16:05–16:13 UTC, startup probe 16:15–16:18 UTC |
| Revision | `83b4f75` plus the uncommitted `--backend` and `compare-backends` changes of the harness |
| Host | Intel Core Ultra 7 265H, 16 logical processors, 31 GB RAM, Windows 11 (10.0.26300) |
| Harness | .NET 10.0.14, X64, Release, tiered compilation off |
| Runtimes | TorchSharp 0.106.0 (`TorchSharp-cpu`, libtorch CPU); Microsoft.ML.OnnxRuntime 1.32.0 (CPU execution provider, `ORT_ENABLE_ALL`, sequential, spinning off) |
| Threads | `OMP_NUM_THREADS=1`, `MKL_NUM_THREADS=1` (production setting); both backends use one intra-op thread |
| Models | Embedded `NeuralNets/*/training_net.dat` and their converted `.onnx` files. Tavla and Portes ship the Backgammon weights |
| Background | No containers running; no builds or tests running |
| Samples | `nn eval`: 1 warmup and 3 measured iterations per process, 2 processes per configuration. The backend order was reversed in the second round. `nn profile`: 1 process per board and backend |

## Commands

From the repository root, in PowerShell:

```powershell
dotnet build src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj -c Release
$env:OMP_NUM_THREADS = "1"; $env:MKL_NUM_THREADS = "1"
$perf = "src/GammonX/GammonX.Server.Performance/GammonX.Server.Performance.csproj"

# per board 1–3, level Expert and Hard, backend torchsharp and onnx
dotnet run --project $perf -c Release --no-build -- nn eval --board 1 --level Expert --backend torchsharp
# per board 1–3 and backend
dotnet run --project $perf -c Release --no-build -- nn profile --board 1 --backend onnx
# once
dotnet run --project $perf -c Release --no-build -- nn compare-backends
```

Each command writes its result lines to the console.

## Decision agreement

`nn compare-backends` evaluates every fixture with both backends:

- Backgammon boards 1–3 of the harness with their benchmark rolls.
- The opening position of every modus with the rolls 1-2, 6-5, 3-1, 1-1, 4-4 and
  6-6.

The TorchSharp evaluation also sends every batch to ONNX Runtime. The output
difference therefore covers the real feature rows of the search. The equity
difference and the selected move come from two independent evaluations, one
per backend.

| Modus | Comparisons | Same move | Rows | Max output difference | Max equity difference | Smallest top-2 gap |
|---|---:|---:|---:|---:|---:|---:|
| Backgammon | 18 | 18 | 257,956 | 3.58e-7 | 6.84e-7 | 3.24e-3 |
| Tavla | 12 | 12 | 63,660 | 2.98e-7 | 4.82e-7 | 3.24e-3 |
| Portes | 12 | 12 | 63,660 | 2.98e-7 | 4.82e-7 | 3.24e-3 |
| Fevga | 12 | 12 | 198 | 1.49e-7 | 2.68e-7 | 2.51e-1 |
| Plakoto | 12 | 12 | 1,197 | 1.49e-7 | 2.68e-7 | 9.84e-3 |
| **Total** | **66** | **66** | **386,671** | **3.58e-7** | **6.84e-7** | **3.24e-3** |

The converter and the parity tests accept output differences up to 1e-5 (see
the [converter README](../scripts/mars-onnx-export/README.md)). Tavla and Portes use
the Backgammon weights and opening position, so their results equal the
Backgammon openings. In 10 of the 12 Fevga openings only one move is legal;
those comparisons check the outputs, not a choice.

## 2-ply (Expert)

Wall and CPU times are the median of six measured iterations (two processes ×
three). Δ is ONNX Runtime relative to TorchSharp.

| Board | Root candidates | Predictions | TorchSharp wall ms | ONNX wall ms | Δ wall | TorchSharp CPU ms | ONNX CPU ms | Δ CPU |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 131 | 104,291 | 6,717 | 5,923 | -11.8 % | 6,633 | 5,977 | -9.9 % |
| 2 | 53 | 28,008 | 1,942 | 1,900 | -2.1 % | 1,977 | 1,969 | -0.4 % |
| 3 | 96 | 61,717 | 3,805 | 3,682 | -3.2 % | 3,797 | 3,773 | -0.6 % |

The `nn profile` runs measure the same evaluation with stage timing. Values
are the median of three iterations in one process.

| Board | Forward passes | TorchSharp ms/pass | ONNX ms/pass | Δ forward | TorchSharp wall ms | ONNX wall ms | Δ wall | TorchSharp CPU ms | ONNX CPU ms | Δ CPU |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 3,305 | 1.582 | 1.513 | -4.4 % | 6,049 | 5,814 | -3.9 % | 6,328 | 5,969 | -5.7 % |
| 2 | 904 | 1.894 | 1.804 | -4.8 % | 1,973 | 1,882 | -4.6 % | 2,016 | 1,906 | -5.4 % |
| 3 | 1,981 | 1.678 | 1.603 | -4.5 % | 3,831 | 3,655 | -4.6 % | 4,031 | 3,719 | -7.8 % |

The search itself does not change: move generation, predictions and batch sizes
(on average 31.0–31.6 rows) are identical for both backends. GC collection
counts differ by at most one per three iterations.

## 1-ply (Hard)

Median wall time of six measured iterations. A Hard evaluation predicts only
the 53 to 131 root candidates, in a few batches. The samples are a few
milliseconds long and vary by up to a factor of two between processes. CPU time is not reported, because its
resolution is 15.6 ms.

| Board | TorchSharp wall ms | ONNX wall ms |
|---|---:|---:|
| 1 | 36.1 | 26.3 |
| 2 | 13.8 | 8.5 |
| 3 | 16.3 | 9.6 |

## Memory and allocation

Process memory after the 2-ply measurements, as the range over the six `nn eval`
Expert processes per backend (MB = 10⁶ bytes). One Backgammon model is loaded.

| Measure | TorchSharp | ONNX Runtime |
|---|---:|---:|
| Private bytes | 159.8–165.3 MB | 43.8–51.9 MB |
| Working set | 152.2–156.4 MB | 87.3–94.8 MB |
| Peak working set | 155.7–157.6 MB | 94.6–94.8 MB |

| Board | TorchSharp allocated per 2-ply | ONNX allocated per 2-ply | TorchSharp `Forward` per pass | ONNX `Forward` per pass |
|---|---:|---:|---:|---:|
| 1 | 377,794,512 B | 371,768,872 B | 2,463 B | 640 B |
| 2 | 103,368,624 B | 101,731,488 B | 2,452 B | 640 B |
| 3 | 223,463,776 B | 219,868,968 B | 2,455 B | 640 B |

Allocations are managed only; native memory of libtorch or ONNX Runtime is not
included.

## Startup

| Measure | TorchSharp | ONNX Runtime |
|---|---:|---:|
| `ModelStartupMs` (load the first model and start the service), 15 processes | 341–437 ms | 4,640–6,549 ms |
| `FirstInferenceMs` (first single-row prediction), 15 processes | 30–54 ms | 23–31 ms |

A separate probe split the first ONNX Runtime model load into its steps. Each
probe ran twice.

| Step | Windows host | Linux, Mars image (`aspnet:10.0`) |
|---|---:|---:|
| Load the native library | 10 ms | 68–83 ms |
| Create the ONNX Runtime environment (`OrtEnv`, once per process) | 4,840–5,027 ms | 216–236 ms |
| Create the first session | 13–22 ms | 92–128 ms |
| Create each further session | 1–3 ms | not measured |

In the container, the probe read its files from a Windows bind mount, so the
Linux times are upper bounds. The cause of the slow environment creation on
Windows was not investigated. It affects local runs on Windows, including
tests, once per process.

## Image size

Both images were built on 2026-12-05 with
`docker build -f src/GammonX/Dockerfile --target mars-server-final --build-arg BUILD_CONFIGURATION=debug`
(the compose configuration), for `linux/amd64`, on the same Docker engine
(29.9.3, containerd image store). The TorchSharp image was built from `83b4f75`,
the ONNX Runtime image from the phase 6 working tree.

| Measure | TorchSharp | ONNX Runtime | Δ |
|---|---:|---:|---:|
| Image size (`docker image inspect`) | 1,002,341,401 B | 418,785,723 B | -58 % |
| `docker save` archive | 236,534,784 B | 120,570,880 B | -49 % |
| `/app` | 508,489,179 B | 40,924,538 B | -92 % |

In the TorchSharp image, `/app` contains:

- 500,423,916 bytes of libtorch native libraries (13 `.so` files, including
  `libtorch_cpu.so` with 461 MB);
- 2,676,192 bytes of TorchSharp managed assemblies and their dependencies
  (`TorchSharp`, `SkiaSharp`, `Google.Protobuf`, `SharpZipLib`,
  `GammonX.Mars.NN.TorchSharp`).

ONNX Runtime for linux-x64 needs 35,504,040 bytes (`libonnxruntime.so`,
`libonnxruntime_providers_shared.so`, `Microsoft.ML.OnnxRuntime.dll`,
`System.Numerics.Tensors.dll`). The `.onnx` models are as large as the `.dat`
models they replace. The image size reported by the containerd image store
includes more than the unpacked layers, so the image shrinks by more than
`/app` does; both images were measured the same way.

## Caveats

- **Relative, not absolute.** The host is a laptop with a hybrid CPU. Its
  absolute single-thread inference speed is not representative of the AWS
  tasks. Compare the two backends with each other, not with production
  response times.
- **Variation between processes.** 2-ply samples of the same configuration vary
  by up to 10 % between processes (board 1 TorchSharp: 6,229–6,883 ms). The
  forward time per pass and the profile runs agree on a 4–5 % gain. The
  11.8 % board 1 gain of the `nn eval` runs is larger than its forward time
  explains.
- **Unpinned hybrid CPU.** The processes were not pinned to a core type. The
  forward times (about 47 µs per row) match the host's slow cores, which run
  the forward pass about 8.5 times slower than its fast cores; see
  [performance-eval-batching.md](performance-eval-batching.md#core-types-of-the-development-host).
  The backend comparison holds, because both backends ran the same way.
- **One intra-op thread.** Only the production setting was measured. Other
  thread counts can change the ratio.
- **Few fixtures outside Backgammon.** Fevga and Plakoto are only compared on
  their opening positions with 198 and 1,197 rows. The converter's parity
  fixtures cover every model with 16 random rows each.
- **One model per process.** Mars.Server loads five models; the memory tables
  show one. The memory of five loaded models was not measured.
