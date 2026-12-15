"""Recover complete Backgammon games from Mars generation spills before merging."""

import argparse
import heapq
import math
import struct
import sys
import tempfile
from codecs import BOM_UTF8
from contextlib import ExitStack
from itertools import groupby
from pathlib import Path
from uuid import UUID


ROW = struct.Struct("<Q16sq")  # DatasetRowSorter.WriteRow: score, .NET Guid, ordinal
THRESHOLD = 0.85 * (1 << 64)
LABELS = b"pWin,pGammonWin,pBackgammonWin,pGammonLoss,pBackgammonLoss"
TRAINING = b"".join(b"f%d," % i for i in range(216)) + LABELS
TRAJECTORY = BOM_UTF8 + b"gameId,turnIndex,isWhite,isTerminal," + LABELS
GAMES = BOM_UTF8 + b"gameId,totalTurns,whiteWon,winnerResult,loserResult"


def read_text(stream):
    """Read BinaryWriter's 7-bit encoded byte length and UTF-8 payload."""
    length = 0
    for shift in (0, 7, 14):
        byte = stream.read(1)
        if not byte:
            raise EOFError
        length |= (byte[0] & 127) << shift
        if byte[0] < 128:
            if not 0 < length <= 16384:
                break
            text = stream.read(length)
            if len(text) != length:
                raise EOFError
            return text
    raise ValueError(f"Invalid string length in {stream.name} near byte {stream.tell()}")


def read_run(path, last):
    """Close each file between chunks so merging thousands of spills needs few handles."""
    offset = 0
    previous = None
    finished = False
    while not finished:
        chunk = []
        with path.open("rb") as stream:
            stream.seek(offset)
            while stream.tell() - offset < 65536:
                header = stream.read(ROW.size)
                if not header:
                    finished = True
                    break
                try:
                    if len(header) != ROW.size:
                        raise EOFError
                    score, guid, ordinal = ROW.unpack(header)
                    data = read_text(stream)
                    trajectory = read_text(stream)
                except EOFError:
                    if not last:
                        raise ValueError(f"Unexpected truncation in {path}") from None
                    print(f"Ignoring unfinished final record in {path.name}", flush=True)
                    finished = True
                    break

                # Canonical GUID text sorts like Guid.CompareTo, unlike its mixed-endian bytes.
                key = score, trajectory[:36], ordinal
                if previous is not None and key <= previous:
                    raise ValueError(f"Rows out of order in {path} near byte {stream.tell()}")
                previous = key
                chunk.append((key, guid, data, trajectory))
            offset = stream.tell()
        yield from chunk


def read_games(path):
    games = {}
    ordinal = 0
    with path.open("rb") as stream:
        if stream.readline().rstrip(b"\r\n") != GAMES:
            raise ValueError("Unexpected dataset.games.csv header")
        for number, line in enumerate(stream, 2):
            if not line.endswith(b"\n"):
                print("Ignoring unfinished final metadata line", flush=True)
                break
            line = line.rstrip(b"\r\n")
            game, count, white, winner, loser = line.split(b",")
            guid = UUID(game.decode("ascii"))
            turns = int(count)
            if (str(guid).encode() != game or game in games or not 1 <= turns <= 250
                    or white not in (b"0", b"1") or winner not in (b"Single", b"Gammon", b"Backgammon")
                    or loser != b"Lost" + winner):
                raise ValueError(f"Invalid or duplicate Backgammon metadata at line {number}")
            # Generation assigns ordinals before sorting, in metadata arrival order.
            games[game] = (guid.bytes_le, ordinal, turns, line)
            ordinal += turns
    return games


def complete_game(rows, game, metadata):
    guid, start, count, _ = metadata
    if len(rows) != count:
        return False
    for turn, ((_, _, ordinal), row_guid, data, trajectory) in enumerate(rows):
        columns = trajectory.split(b",")
        if (ordinal != start + turn or row_guid != guid or len(columns) != 9
                or columns[0] != game or columns[1] != b"%d" % turn
                or columns[2] not in (b"0", b"1")
                or columns[3] != (b"1" if turn == count - 1 else b"0")):
            return False
        if data.count(b",") != 220:
            raise ValueError("Expected Backgammon rows with 216 features and five labels")
        if (b"\n" in data or b"\r" in data or b"\n" in trajectory or b"\r" in trajectory
                or not all(map(math.isfinite, map(float, data.split(b","))))
                or not all(map(math.isfinite, map(float, columns[4:])))):
            return False
    return True


def recover(source, destination):
    source = source.resolve(strict=True)
    destination = destination.absolute()
    if destination.exists() or destination.is_symlink():
        raise ValueError("Choose a new output directory that does not exist")
    if source in destination.resolve().parents:
        raise ValueError("Choose an output directory outside the scratch directory")
    paths = list((source / "rows").glob("*.run"))
    if not paths or any(not p.stem.startswith("0-") for p in paths):
        raise ValueError("Expected generation files rows/0-*.run before any merge pass")
    paths.sort(key=lambda p: int(p.stem[2:]))
    if any(p.name != f"0-{i}.run" for i, p in enumerate(paths)):
        raise ValueError("Missing or misnamed spill files. Check the source directory.")
    games = read_games(source / "dataset.games.csv")
    print(f"Found {len(paths):,} runs and {len(games):,} metadata entries", flush=True)
    streams = [read_run(path, path == paths[-1]) for path in paths]
    merged = heapq.merge(*streams, key=lambda row: row[0])
    recovered = set()
    counts = [0, 0]
    skipped = 0

    with tempfile.TemporaryDirectory(dir=destination.parent, prefix=".recover-") as temp:
        stage = Path(temp) / "dataset"
        stage.mkdir()
        with ExitStack() as files:
            outputs = []
            for name in ("recovered", "recovered.val"):
                data = files.enter_context((stage / f"{name}.csv").open("xb"))
                trajectory = files.enter_context((stage / f"{name}.trajectory.csv").open("xb"))
                data.write(TRAINING + b"\n")
                trajectory.write(TRAJECTORY + b"\n")
                outputs.append((data, trajectory))

            # A spill boundary can bisect a game. Merge before deciding completeness.
            for (score, game), group in groupby(merged, key=lambda row: row[0][:2]):
                rows = list(group)
                if game not in games or not complete_game(rows, game, games[game]):
                    skipped += 1
                    continue
                if game in recovered:
                    raise ValueError(f"Duplicate game {game.decode()}")
                recovered.add(game)
                partition = int(score >= THRESHOLD)
                data, trajectory = outputs[partition]
                for _, _, features, position in rows:
                    data.write(features + b"\n")
                    trajectory.write(position + b"\n")
                counts[partition] += len(rows)
                if len(recovered) % 10000 == 0:
                    print(f"Recovered {len(recovered):,} games, {sum(counts):,} rows", flush=True)

            if not recovered:
                raise ValueError("No complete games found")
            with (stage / "recovered.games.csv").open("xb") as output:
                output.write(GAMES + b"\n")
                for game, (_, _, _, line) in games.items():
                    if game in recovered:
                        output.write(line + b"\n")
        stage.rename(destination)

    print(f"Recovered {len(recovered):,} games, {sum(counts):,} rows "
          f"({counts[0]:,} training, {counts[1]:,} validation) in {destination}")
    print(f"Skipped {skipped:,} incomplete or unmatched groups. "
          f"{len(games) - len(recovered):,} metadata entries excluded.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scratch", type=Path, help="Stopped .mars-dataset-* directory")
    parser.add_argument("output", type=Path, help="New directory outside the scratch directory")
    args = parser.parse_args()
    try:
        recover(args.scratch, args.output)
    except (OSError, ValueError) as error:
        sys.exit(f"Recovery failed: {error}")
