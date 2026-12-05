"""Reads the state-dict format that TorchSharp's ``Module.save`` writes.

Layout (all integers are unsigned LEB128, as written by TorchSharp's ``BinaryWriter.Encode``):

* entry count
* per entry:
  * name: .NET ``BinaryWriter`` string (7-bit encoded byte length, UTF-8 bytes)
  * dtype: TorchSharp ``ScalarType`` code (6 = Float32)
  * rank, followed by one value per dimension
  * raw little-endian tensor data
"""

from pathlib import Path

import numpy as np

# TorchSharp ScalarType codes; the Mars nets only store Float32 parameters.
_DTYPES = {6: np.dtype("<f4")}


def _read_varint(stream) -> int:
    result = 0
    shift = 0
    while True:
        chunk = stream.read(1)
        if not chunk:
            raise ValueError("Unexpected end of file while reading a length or dimension.")
        value = chunk[0]
        result |= (value & 0x7F) << shift
        if value & 0x80 == 0:
            return result
        shift += 7


def _read_exact(stream, size: int) -> bytes:
    data = stream.read(size)
    if len(data) != size:
        raise ValueError(f"Unexpected end of file: expected {size} bytes, got {len(data)}.")
    return data


def read_state_dict(path: Path) -> dict[str, np.ndarray]:
    """Returns the parameters of a TorchSharp ``.dat`` file by name.

    Raises ``ValueError`` for unsupported dtypes, truncated data, or trailing bytes.
    """
    state: dict[str, np.ndarray] = {}
    with open(path, "rb") as stream:
        count = _read_varint(stream)
        for _ in range(count):
            name = _read_exact(stream, _read_varint(stream)).decode("utf-8")
            dtype_code = _read_varint(stream)
            dtype = _DTYPES.get(dtype_code)
            if dtype is None:
                raise ValueError(f"Parameter '{name}' uses unsupported TorchSharp dtype code {dtype_code}.")
            rank = _read_varint(stream)
            shape = tuple(_read_varint(stream) for _ in range(rank))
            size = int(np.prod(shape, dtype=np.int64)) * dtype.itemsize
            values = np.frombuffer(_read_exact(stream, size), dtype=dtype).reshape(shape)
            if name in state:
                raise ValueError(f"Parameter '{name}' is stored twice.")
            state[name] = values.astype(np.float32, copy=True)

        if stream.read(1):
            raise ValueError(f"'{path}' contains data after the last parameter.")

    return state
