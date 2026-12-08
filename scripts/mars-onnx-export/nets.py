"""PyTorch mirrors of the TorchSharp nets in GammonX.Mars.NN.TorchSharp/Nets.

Keep this file in sync with DefaultNet.cs, FevgaNet.cs, PlakotoNet.cs and
NetModelMetadata.OutputCount. The TorchSharp parity test fails when the mirror
and the C# forward pass disagree.
"""

from dataclasses import dataclass

import torch
from torch import nn

MODI = ("Backgammon", "Tavla", "Portes", "Fevga", "Plakoto")
ARCHITECTURES = ("A", "B")
OUTPUT_MODES = ("LegacyIndependentSigmoid", "MonotonicCumulative")

# hidden layer widths per (net, architecture), see InitializeModelArchitecture of each net
_HIDDEN = {
    ("DefaultNet", "A"): (256, 128, 64),
    ("DefaultNet", "B"): (384, 192, 96),
    ("FevgaNet", "A"): (256, 128, 64),
    ("FevgaNet", "B"): (384, 192, 96),
    ("PlakotoNet", "A"): (256, 128, 64),
    ("PlakotoNet", "B"): (440, 220, 110),
}


@dataclass(frozen=True)
class NetLayout:
    """Describes the network that a metadata sidecar selects."""

    net: str
    feature_count: int
    hidden: tuple[int, int, int]
    output_count: int
    cumulative: bool


def layout_for(modus: str, architecture: str, output_mode: str) -> NetLayout:
    """Returns the layout for the metadata values, mirroring NetModelMetadata.Validate."""
    if modus not in MODI:
        raise ValueError(f"Unknown modus '{modus}'.")
    if architecture not in ARCHITECTURES:
        raise ValueError(f"Unknown architecture '{architecture}'.")
    if output_mode not in OUTPUT_MODES:
        raise ValueError(f"Unknown output mode '{output_mode}'.")

    net = {"Fevga": "FevgaNet", "Plakoto": "PlakotoNet"}.get(modus, "DefaultNet")
    feature_count = 266 if net == "PlakotoNet" else 216
    if net == "DefaultNet":
        output_count = 5
    else:
        output_count = 1 if architecture == "A" else 3

    cumulative = output_mode == "MonotonicCumulative"
    if output_count == 1 and cumulative:
        raise ValueError(f"The single-head {modus} model cannot use cumulative output semantics.")

    return NetLayout(net, feature_count, _HIDDEN[(net, architecture)], output_count, cumulative)


class MarsNet(nn.Module):
    """Four dense layers with ReLU and sigmoid heads, like the TorchSharp nets.

    Unlike the TorchSharp nets, the output is always rank 2 ``[batch, output_count]``;
    the legacy single-head ``squeeze(-1)`` is not applied (ONNX contract).
    Dropout is omitted because it has p = 0 and is the identity in evaluation mode.
    """

    def __init__(self, layout: NetLayout):
        super().__init__()
        first, second, third = layout.hidden
        self._fc1 = nn.Linear(layout.feature_count, first)
        self._fc2 = nn.Linear(first, second)
        self._fc3 = nn.Linear(second, third)
        self._fc4 = nn.Linear(third, layout.output_count)
        self.output_count = layout.output_count
        self.cumulative = layout.cumulative

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        hidden = torch.relu(self._fc1(x))
        hidden = torch.relu(self._fc2(hidden))
        hidden = torch.relu(self._fc3(hidden))
        gates = torch.sigmoid(self._fc4(hidden))

        if not self.cumulative:
            return gates

        # the operation order matches the C# forward passes to keep float results identical
        p_win = gates[:, 0]
        p_loss = torch.ones_like(p_win) - p_win
        if self.output_count == 5:
            p_gammon_win = p_win * gates[:, 1]
            p_backgammon_win = p_gammon_win * gates[:, 2]
            p_gammon_loss = p_loss * gates[:, 3]
            p_backgammon_loss = p_gammon_loss * gates[:, 4]
            return torch.stack([p_win, p_gammon_win, p_backgammon_win, p_gammon_loss, p_backgammon_loss], dim=1)

        p_gammon_win = p_win * gates[:, 1]
        p_gammon_loss = p_loss * gates[:, 2]
        return torch.stack([p_win, p_gammon_win, p_gammon_loss], dim=1)


def expected_state_shapes(layout: NetLayout) -> dict[str, tuple[int, ...]]:
    """Returns the parameter names and shapes that a TorchSharp ``.dat`` file must contain."""
    widths = (layout.feature_count, *layout.hidden, layout.output_count)
    shapes: dict[str, tuple[int, ...]] = {}
    for index in range(4):
        shapes[f"_fc{index + 1}.weight"] = (widths[index + 1], widths[index])
        shapes[f"_fc{index + 1}.bias"] = (widths[index + 1],)
    return shapes
