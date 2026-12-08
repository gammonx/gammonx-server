# TODO: allocation-free position dedupe in move generation

## Problem

`GetUniqueLegalMoveSequences` allocates about 88 KB per call. In a board 1 2-ply
evaluation that is about 243 MB, 65 % of all managed allocations: 2,752 calls,
247,078 raw sequences reduced to 104,422 unique ones. The memory is short-lived
garbage, not resident memory (the Mars container stays at 67–69 MB), so the cost
is CPU: allocation and about 30 gen0 collections per evaluation. Expected gain:
about 5 % in the 0.25 vCPU container, more on a fast core, where move generation
is about 19 % of the wall time.

## Idea

[`ExploreUniqueBoardsRecursively`](../../src/GammonX/GammonX.Engine/Services/boards/BoardBaseServiceImpl.cs)
stores a full board copy (`CreatePositionSnapshot()`) for every position it
remembers:

- `seen`: one snapshot per unique end position and dice usage
  (`DiceUse.All` / `Highest` / `Partial`);
- `repeatedStates` (doubles only): one snapshot per intermediate position and
  number of remaining dice.

Replace the snapshots with a flat key arena like
[`ReplyPositionIndex`](../../src/GammonX/GammonX.Mars.NN/Services/ReplyPositionIndex.cs):
fields, pinned fields, bar and bear-off counts copied into a reusable `int[]`,
looked up by hash.

## Why the results stay identical

- `seen` uses `BoardBaseImpl.Equals`: fields, bear-off counts and the variant
  state (bar; pinned fields in Plakoto; also the doubling cube in Backgammon).
- Game modus and doubling cube cannot change within one call, so the key above
  makes exactly the same dedupe decisions.
- The traversal does not change, only how visited positions are stored. The
  sequences, their order and the kept representative stay the same. This
  matters because the order breaks ties between equal equities.

## Not covered by the index

Other allocations in move generation remain:

- `MoveCheckerTo` / `UndoMove` write a history event for every step of the
  search;
- `GetMovesForDiceRoll` builds a new list per step; every result becomes a
  `MoveSequenceModel`;
- `FilterSequencesByDiceRules`, `ToHashSet` and `ToArray` at the end.

The share of the snapshots in the 243 MB is not measured; the rough estimate is
20–35 %.

## Plan

- [ ] Measure the allocations of a board 1 2-ply evaluation by source
  (snapshots, history events, move lists, final filtering); decide on the scope.
- [ ] Move `ReplyPositionIndex` into `GammonX.Engine` as an internal type and
  reference it from `GammonX.Mars.NN` via `InternalsVisibleTo`.
- [ ] Extend the key with the dice usage for `seen`; one index per number of
  remaining dice for `repeatedStates`; reuse the storage across calls.
- [ ] Optional, if the measurement shows a large share: traverse without writing
  history events.
- [ ] Prove identical output: a parity check of the sequences (content and
  order) over seeded random positions of all five modi, like
  `nn feature-parity`, plus the engine and Mars test suites.
- [ ] Measure 2-ply wall/CPU on a pinned fast core and in the container
  (`--cpus=0.25 --memory=500m`), paired rounds against the previous build.
- [ ] Separate branch: the engine is shared with the game server.
