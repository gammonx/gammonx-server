"""Converts TorchSharp Mars models (.dat + .dat.meta.json) to ONNX models for GammonX.Mars.NN.Onnx.

Usage:
    python export_onnx.py --models-dir <dir with {modus}/training_net.dat>
    python export_onnx.py --model <path/to/training_net.dat> [--model ...]

For every model the converter writes, next to the .dat file:
    training_net.onnx         the ONNX model (input "features", output "outcomes")
    training_net.parity.json  fixed input rows and the PyTorch outputs for the C# parity tests

See README.md for the contract and the model promotion workflow.
"""

import argparse
import hashlib
import io
import json
import sys
import warnings
from pathlib import Path

import numpy as np
import onnx
import onnxruntime
import torch

from nets import MarsNet, NetLayout, expected_state_shapes, layout_for
from torchsharp_format import read_state_dict

# Version of the ONNX contract (names, shapes, metadata keys) consumed by GammonX.Mars.NN.Onnx.
CONTRACT_VERSION = 1
# Must be supported by the pinned Microsoft.ML.OnnxRuntime package of GammonX.Mars.NN.Onnx.
OPSET = 18
# Only version 2 sidecars carry the architecture and output mode explicitly.
SIDECAR_FORMAT_VERSION = 2
INPUT_NAME = "features"
OUTPUT_NAME = "outcomes"
TOLERANCE = 1e-5
PARITY_ROWS = 16
PARITY_SEED = 20261205
MAX_EXPORT_BATCH = 4096


def load_sidecar(model_path: Path) -> tuple[str, dict]:
    sidecar_path = model_path.with_name(model_path.name + ".meta.json")
    if not sidecar_path.is_file():
        raise ValueError(f"'{sidecar_path}' is missing. Re-save the model with the training app to create it.")

    text = sidecar_path.read_text(encoding="utf-8-sig")
    metadata = json.loads(text)
    if metadata.get("FormatVersion") != SIDECAR_FORMAT_VERSION:
        raise ValueError(
            f"'{sidecar_path}' has format version {metadata.get('FormatVersion')}; "
            f"re-save the model with the training app to write version {SIDECAR_FORMAT_VERSION}.")
    return text, metadata


def build_model(model_path: Path, metadata: dict) -> tuple[MarsNet, NetLayout]:
    layout = layout_for(metadata["Modus"], metadata["Architecture"], metadata["OutputMode"])
    state = read_state_dict(model_path)

    expected = expected_state_shapes(layout)
    actual = {name: tuple(values.shape) for name, values in state.items()}
    if actual != expected:
        raise ValueError(f"'{model_path}' does not match the {layout.net} layout: expected {expected}, found {actual}.")

    model = MarsNet(layout)
    model.load_state_dict({name: torch.from_numpy(values) for name, values in state.items()}, strict=True)
    model.eval()
    return model, layout


def export(model: MarsNet, layout: NetLayout, onnx_path: Path) -> None:
    example = torch.zeros(2, layout.feature_count, dtype=torch.float32)
    batch = torch.export.Dim("batch", min=1, max=MAX_EXPORT_BATCH)
    with warnings.catch_warnings():
        # the exporter warns about optional torchvision operators that the Mars nets do not use
        warnings.simplefilter("ignore")
        torch.onnx.export(
            model,
            (example,),
            str(onnx_path),
            input_names=[INPUT_NAME],
            output_names=[OUTPUT_NAME],
            dynamic_shapes={"x": {0: batch}},
            opset_version=OPSET,
            dynamo=True,
            external_data=False,
            optimize=True,
            verbose=False,
        )


def strip_export_details(model: onnx.ModelProto) -> None:
    """Removes exporter debug metadata such as per-node stack traces.

    The dynamo exporter records the absolute path of nets.py in every node, which leaks local
    paths into committed models and makes the bytes depend on the converting machine.
    """
    graphs = [model.graph, *(function for function in model.functions)]
    for graph in graphs:
        graph.doc_string = ""
        for node in graph.node:
            node.doc_string = ""
            del node.metadata_props[:]
    for value in [*model.graph.input, *model.graph.output, *model.graph.value_info]:
        value.doc_string = ""
        del value.metadata_props[:]
    for tensor in model.graph.initializer:
        tensor.doc_string = ""
        del tensor.metadata_props[:]
    model.doc_string = ""


def add_metadata(onnx_path: Path, sidecar_text: str, source_sha256: str) -> onnx.ModelProto:
    model = onnx.load(str(onnx_path))
    strip_export_details(model)
    props = {
        "gammonx.contract_version": str(CONTRACT_VERSION),
        "gammonx.net_metadata": sidecar_text.strip(),
        "gammonx.source_sha256": source_sha256,
    }
    onnx.helper.set_model_props(model, props)
    onnx.checker.check_model(model, full_check=True)
    onnx.save(model, str(onnx_path))
    return model


def verify_contract(model: onnx.ModelProto, layout: NetLayout) -> None:
    def describe(value_info):
        dims = value_info.type.tensor_type.shape.dim
        return (
            value_info.name,
            value_info.type.tensor_type.elem_type,
            [dim.dim_param or dim.dim_value for dim in dims],
        )

    inputs = [describe(value) for value in model.graph.input]
    outputs = [describe(value) for value in model.graph.output]
    float_type = onnx.TensorProto.FLOAT
    if len(inputs) != 1 or inputs[0][0] != INPUT_NAME or inputs[0][1] != float_type or inputs[0][2][1] != layout.feature_count:
        raise ValueError(f"Unexpected ONNX input {inputs}.")
    if len(outputs) != 1 or outputs[0][0] != OUTPUT_NAME or outputs[0][1] != float_type or outputs[0][2][1] != layout.output_count:
        raise ValueError(f"Unexpected ONNX output {outputs}.")
    if isinstance(inputs[0][2][0], int) or isinstance(outputs[0][2][0], int):
        raise ValueError("The batch dimension must be dynamic.")


def parity_inputs(feature_count: int) -> np.ndarray:
    rng = np.random.default_rng(PARITY_SEED)
    rows = rng.random((PARITY_ROWS, feature_count), dtype=np.float32)
    rows[0, :] = 0.0
    return rows


def verify_runtime(model: MarsNet, layout: NetLayout, onnx_path: Path, inputs: np.ndarray) -> tuple[np.ndarray, float]:
    session = onnxruntime.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    rng = np.random.default_rng(PARITY_SEED + 1)
    batches = [inputs, inputs[:1], rng.random((32, layout.feature_count), dtype=np.float32)]

    expected_parity = None
    max_difference = 0.0
    for batch in batches:
        with torch.no_grad():
            expected = model(torch.from_numpy(batch)).numpy()
        actual = session.run([OUTPUT_NAME], {INPUT_NAME: batch})[0]
        if actual.shape != expected.shape: # type: ignore
            raise ValueError(f"ONNX Runtime returned shape {actual.shape}, PyTorch {expected.shape}.") # type: ignore
        max_difference = max(max_difference, float(np.abs(actual - expected).max()))
        if expected_parity is None:
            expected_parity = expected

    if max_difference > TOLERANCE:
        raise ValueError(f"ONNX Runtime differs from PyTorch by {max_difference:.3e} (tolerance {TOLERANCE}).")
    return expected_parity, max_difference # type: ignore


def write_parity(path: Path, metadata: dict, layout: NetLayout, source_sha256: str, inputs: np.ndarray, expected: np.ndarray) -> None:
    fixture = {
        "contractVersion": CONTRACT_VERSION,
        "modus": metadata["Modus"],
        "sourceSha256": source_sha256,
        "featureCount": layout.feature_count,
        "outputCount": layout.output_count,
        "tolerance": TOLERANCE,
        "inputs": [[float(value) for value in row] for row in inputs],
        "expected": [[float(value) for value in row] for row in expected],
    }
    path.write_text(json.dumps(fixture, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")


def convert(model_path: Path) -> None:
    sidecar_text, metadata = load_sidecar(model_path)
    model, layout = build_model(model_path, metadata)
    source_sha256 = hashlib.sha256(model_path.read_bytes()).hexdigest()

    onnx_path = model_path.with_suffix(".onnx")
    parity_path = model_path.with_suffix(".parity.json")
    export(model, layout, onnx_path)
    onnx_model = add_metadata(onnx_path, sidecar_text, source_sha256)
    verify_contract(onnx_model, layout)

    inputs = parity_inputs(layout.feature_count)
    expected, max_difference = verify_runtime(model, layout, onnx_path, inputs)
    write_parity(parity_path, metadata, layout, source_sha256, inputs, expected)

    print(
        f"{metadata['Modus']}: {model_path.name} -> {onnx_path.name} "
        f"({layout.net} {metadata['Architecture']}, {layout.output_count} heads, "
        f"max |onnx - torch| = {max_difference:.2e})")


def main() -> int:
    # the ONNX exporter prints non-ASCII status symbols; Windows consoles default to a legacy code page
    for stream in (sys.stdout, sys.stderr):
        if isinstance(stream, io.TextIOWrapper):
            stream.reconfigure(encoding="utf-8", errors="replace")

    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--models-dir", type=Path, help="directory with one {modus}/training_net.dat per game modus")
    group.add_argument("--model", type=Path, action="append", help="path to a training_net.dat file; repeatable")
    arguments = parser.parse_args()

    model_paths = sorted(arguments.models_dir.glob("*/training_net.dat")) if arguments.models_dir else arguments.model
    if not model_paths:
        print("No models found.", file=sys.stderr)
        return 1

    torch.manual_seed(0)
    for model_path in model_paths:
        convert(model_path)
    return 0


if __name__ == "__main__":
    sys.exit(main())
