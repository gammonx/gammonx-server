# Mars ONNX export

Converts the TorchSharp models of the Mars bot (`training_net.dat` plus its
`training_net.dat.meta.json` sidecar) to ONNX models for `GammonX.Mars.NN.Onnx`.
Training and the training app's own inference keep using TorchSharp; only the
production inference reads the `.onnx` files.

TorchSharp has no ONNX exporter, so the converter reads the `.dat` weights in
Python, loads them into PyTorch mirrors of the C# nets and exports those.

## Setup

Tested with Python 3.13 on Windows. Run from the repository root:

```powershell
python -m venv scripts/mars-onnx-export/.venv
scripts/mars-onnx-export/.venv/Scripts/python -m pip install -r scripts/mars-onnx-export/requirements.txt
```

On Linux or macOS the interpreter is `scripts/mars-onnx-export/.venv/bin/python`.
`requirements.txt` pins exact versions, including the CPU build of `torch` and the
`onnxruntime` version that matches the `Microsoft.ML.OnnxRuntime` package of
`GammonX.Mars.NN.Onnx`. The `.venv` folder is git-ignored. Select it as the Python
interpreter in your editor, otherwise the imports show as unresolved.

## Convert

Convert every model of the Mars server:

```powershell
scripts/mars-onnx-export/.venv/Scripts/python scripts/mars-onnx-export/export_onnx.py --models-dir src/GammonX/GammonX.Mars.Server/NeuralNets
```

Convert single models with `--model <path/to/model.dat>` (repeatable). The model
can be anywhere, for example a candidate in the training output directory; its
sidecar must be named `<model>.dat.meta.json`. For every model the converter writes
two files next to the `.dat`, with the same base name:

| File | Purpose |
|---|---|
| `<model>.onnx` | production model |
| `<model>.parity.json` | 16 fixed input rows and the PyTorch outputs, used by the C# parity tests |

The output is reproducible: converting the same `.dat` and sidecar again, on any
machine or in any directory, writes byte-identical files. The converter removes the
exporter's debug metadata (per-node stack traces with absolute local paths), so
re-running `--models-dir` only changes the files of models whose `.dat` or sidecar
changed.

The converter fails without writing a fixture when:

- the sidecar is missing or not format version 2;
- the weights do not match the layout selected by the sidecar;
- the ONNX model breaks the contract below;
- ONNX Runtime and PyTorch differ by more than 1e-5.

Re-save older models with the training app first.

## ONNX contract (version 1)

| Item | Value |
|---|---|
| Input | `features`, float32, `[batch, F]`, dynamic batch; F = 216 (Backgammon, Tavla, Portes, Fevga) or 266 (Plakoto) |
| Output | `outcomes`, float32, always `[batch, O]`; O = 5 (Backgammon, Tavla, Portes), 3 (Fevga/Plakoto B), 1 (Fevga/Plakoto A) |
| Output values | physical head order of the TorchSharp `forward`, including the `MonotonicCumulative` outcome hierarchy |
| Opset | 18 (exported with the dynamo-based `torch.onnx` exporter) |
| `gammonx.contract_version` | `1` |
| `gammonx.net_metadata` | the `.dat.meta.json` sidecar, unchanged |
| `gammonx.source_sha256` | SHA-256 (lowercase hex) of the source `.dat` |

The PyTorch mirrors in [nets.py](nets.py) must follow the C# nets in
`GammonX.Mars.NN.TorchSharp/Nets`. A changed architecture or output mode needs the
same change in both places; the parity tests fail otherwise.

## Model promotion workflow

A new model version comes from the training app as a `.dat` plus its version 2
`.dat.meta.json` sidecar, for example `training_net.td070.gen14.dat`. The Mars server
embeds and runs only `training_net.onnx`; the `.dat` and the sidecar stay in the
repository as the conversion source and for the TorchSharp parity test. To promote a
model for one modus:

1. Copy the promoted `.dat` and `.dat.meta.json` into
   `src/GammonX/GammonX.Mars.Server/NeuralNets/{modus}/` as `training_net.dat` and
   `training_net.dat.meta.json`. The sidecar keeps the original file name in `Name`
   as lineage.
2. Run the converter for that model, for example
   `--model src/GammonX/GammonX.Mars.Server/NeuralNets/Fevga/training_net.dat`.
   It regenerates `training_net.onnx` and `training_net.parity.json`.
3. Run the parity tests. The TorchSharp test checks the fixture against the `.dat`
   (hash and outputs), the ONNX test checks the fixture against the `.onnx`:

   ```powershell
   dotnet test src/GammonX/GammonX.Mars.NN.TorchSharp.Tests/GammonX.Mars.NN.TorchSharp.Tests.csproj --filter "FullyQualifiedName~ModelParityTests"
   dotnet test src/GammonX/GammonX.Mars.NN.Onnx.Tests/GammonX.Mars.NN.Onnx.Tests.csproj --filter "FullyQualifiedName~ModelParityTests"
   ```

4. Update the modus `README.md` with the model lineage.

Commit the `.dat`, the sidecar, the `.onnx` and the parity fixture together. A
forgotten conversion is caught by the tests: a new `.dat` with an old fixture fails
the TorchSharp hash check, and a new fixture with an old `.onnx` fails the ONNX hash
check.

A new architecture or output mode is not only a weight change. It needs the same
change in [nets.py](nets.py) and in the C# nets, and possibly a new ONNX contract
version.
