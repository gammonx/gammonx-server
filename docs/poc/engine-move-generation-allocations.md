# Engine move generation: allocations, board geometry, position keys

Branch: `engine-movegen-allocations` off `main` (the engine is shared with the
game server, so this does not go into a Mars branch). No ticket.

## Problem

`GetUniqueLegalMoveSequences` allocates about 88 KB per call. In a board 1 2-ply
evaluation that is about 243 MB, 65 % of all managed allocations: 2,752 calls,
247,078 raw sequences reduced to 104,422 unique ones. The memory is short-lived
garbage, not resident memory (the Mars container stays at 67–69 MB), so the cost
is CPU: allocation and about 30 gen0 collections per evaluation. Expected gain:
about 5 % in the 0.25 vCPU container, more on a fast core, where move generation
is about 19 % of the wall time.

Allocation sources in the traversal
([`BoardBaseServiceImpl`](../../src/GammonX/GammonX.Engine/Services/boards/BoardBaseServiceImpl.cs)):

- `seen` / `repeatedStates`: a full board copy (`CreatePositionSnapshot()`) for
  every remembered position;
- `MoveCheckerTo` / `UndoMove`: a history event per step (event, value, tuple
  array, `params` array, LINQ); `UndoMove` reads the hit event back through
  `GetValue()`, which allocates a `Tuple`;
- `GetMovesForDiceRoll`: a new `List<MoveModel>` and a `MoveModel` per move per
  step; `GetMoveableCheckerFields` a new `List<int>` per step;
- `FilterSequencesByDiceRules`, `ToHashSet`, `ToArray`, `rolls.ToList()`.

Invocation and allocation sources in the board rules, called for every
candidate move:

- `IBoardModel` exposes the rules as delegates (`MoveOperator`,
  `RecoverRollOperator`, `CanBearOffOperator`, `IsInHomeOperator`,
  `IsInStartOperator`); several getters create a new delegate on every read
  (`=> Move`);
- LINQ lambdas in the hot path: `CanBearOff` (`Skip/Take/Any`),
  `PlakotoBoardService.CanBearOffChecker` (`FirstOrDefault`),
  `FevgaBoardService.HasPassedOpponentsStart` / `GetFurthestCheckerIndex`
  (`ToList`, `FindIndex`, `Where/Sum`), `GetPipCount` (`Func<int, bool>`);
- `FevgaBoardService.CreatesAnInvalidStartFieldPrime` deep-clones the board
  including its history for every candidate move into the opponent's start
  range;
- `ExploreLegalMoveSequences` takes a `Func<IReadOnlyList<MoveModel>, bool>`;
  the Mars contact and prime features pass a capturing lambda for each of the
  21 rolls and both colors.

Mars already avoids part of this on its side:
[`FeatureGeometry`](../../src/GammonX/GammonX.Mars.NN/Features/FeatureGeometry.cs)
precomputes the operator results per board type and color,
[`FeatureView`](../../src/GammonX/GammonX.Mars.NN/Features/FeatureView.cs)
reads fields, pins and bar once, and
[`ReplyPositionIndex`](../../src/GammonX/GammonX.Mars.NN/Services/ReplyPositionIndex.cs)
dedupes positions with a flat `int` key arena, hashing the key bytes and
comparing spans.

## Goal

1. Board geometry and a read-once board view live in `GammonX.Engine`; Mars
   features use them instead of their own copies.
2. Board models and board services evaluate rules without delegates, LINQ
   lambdas or board clones in the move-generation path.
3. Board equality and hashing use a flat position key, like
   `ReplyPositionIndex`; one engine position index serves move generation and
   Mars reply dedupe.
4. Move generation stops allocating per step; only kept results allocate.

Constraint for every phase: identical results. Move sequences, their order and
the kept representative stay the same (the order breaks ties between equal
equities), and every Mars feature value stays bit-identical.

## Decisions

- [x] Breaking change to the public `IBoardModel`: the five `Func` operator
  properties are removed, not kept next to the new API (nothing outside this
  repository consumes the engine; AGENTS.md: no backward compatibility).
- [x] Geometry is owned by the board model type: each model class holds one
  static geometry per color, exposed through `IBoardModel.Geometry`. The
  `Type`-keyed cache of `FeatureGeometry` and its "other board type of the same
  modus" test become obsolete.
- [x] Board-reading helpers that encode game rules (own count, pinned count,
  bar, movement position, home/start membership, made point) move into the
  engine view. Feature-only aggregates (`RearDistance`, `BearOffDistance`)
  stay in `GammonX.Mars.NN` as extensions of the engine view.
- [x] The position index becomes an engine-internal type, visible to
  `GammonX.Mars.NN` through an `InternalsVisibleTo` item in the csproj.
- [x] The position key includes the doubling cube for Backgammon, so that
  `Equals` keeps its current meaning. For Mars reply dedupe the cube is
  constant per root candidate, so the ids and their order do not change.
- [x] Move-generation scratch storage (index arenas, move buffers, undo stack)
  is rented per call from a per-thread cache; board services stay stateless and
  thread-safe.
- [x] The search uses an internal step/undo that records an undo struct instead
  of history events. Public `MoveCheckerTo` / `UndoMove` keep writing history,
  because gameplay and the server's undo rely on it.
- [x] (Phase 0 finding) Mars applies and undoes all 2-ply replies with the
  public `MoveCheckerTo` / `UndoMove`, so a large share of the history
  allocations lies outside move generation. Phase 5 therefore also exposes the
  history-free apply/undo to `GammonX.Mars.NN` (`InternalsVisibleTo`) for the
  reply and candidate application, and makes the history events themselves
  cheap (typed move and hit values, no tuple arrays, LINQ or `params` arrays)
  for the remaining gameplay callers. `IHistoryEventValue.GetValue()` keeps its
  return types.
- [x] The phase order stays as planned although history events are the largest
  source: Phases 1–2 rewrite the rule code that the history-free step calls,
  so doing Phase 5 first would mean rewriting it twice.
- [x] A permanent `nn movegen-parity` command proves identical move generation,
  like `nn feature-parity` does for features; both reference files stay outside
  the repository.
- [ ] Measurement results go into a new `docs/performance-move-generation.md`,
  linked from AGENTS.md (confirm, or name an existing performance doc).

## Phase 0: baseline and parity references

- [x] Create branch `engine-movegen-allocations` off `main`.
- [x] Add `nn movegen-parity --write PATH | --check PATH` to
  `GammonX.Server.Performance`: seeded random games of all five modi, both
  colors, all 21 rolls per position; record the output of
  `GetUniqueLegalMoveSequences`, `GetLegalMoveSequences`, the callback order of
  `ExploreLegalMoveSequences`, `CanUseAnyRoll` and both pip counts. Content and
  order of moves and used dice count. Document it in the Performance README.
  (Also records `ResolveMoveSequence` for the first move and leading chain of
  every unique sequence and the early exit of `ExploreLegalMoveSequences`; the
  legal sequences and visit orders are stored as count plus SHA-256 prefix.
  Feature and move parity share one streaming compare.)
- [x] Write both references from the unchanged engine:
  `nn movegen-parity --write`, `nn feature-parity --write`.
- [x] Measure allocations of a board 1 2-ply evaluation by source (snapshots,
  history events, move lists, rule checks, final filtering) with the
  thread-local stage deltas of `EvaluationMetrics`; record the 2-ply wall/CPU
  time pinned to CPUs 2–9 and in the container (`--cpus=0.25 --memory=500m`).
  (`nn profile` now also samples allocations by type, which attributes the
  sources that have no stage of their own.)

Done when: both references exist, `nn movegen-parity --check` passes against
itself, and the baseline numbers per source are recorded under Results.

## Phase 1: board geometry and board view in the engine

- [ ] Add `BoardGeometry` (per color) to `GammonX.Engine.Models`: movement
  position per board index, board index per movement position, home and start
  membership tables, and the destination/recovered-roll lookups including bar
  (`-1`/`24`) and bear-off (`±100`) positions and distances up to 24 (the server
  sums up to four dice). Each model class creates its geometry once,
  statically, from its current operators; `IBoardModel.Geometry` exposes it.
- [ ] Add a read-once `BoardView` (readonly struct): fields, pinned fields, bar,
  block amount and color geometry, with the rule helpers of `FeatureView` and
  `FeatureBoardGeometry.OwnCount` / `BarCount`.
- [ ] Engine tests: for every modus and color, every table entry equals the
  current operator result (port of `FeatureGeometryTests.TablesMatchTheBoardOperators`).
- [ ] Mars: `FeatureView`, `FeatureGeometry` and `FeatureBoardGeometry` are
  replaced by the engine view plus feature extensions; delete them and
  `FeatureGeometryTests`.

Done when: build without warnings, engine and Mars.NN tests pass,
`nn feature-parity --check` reports 0 mismatches.

## Phase 2: no delegates or invocations in board rules and services

- [ ] Remove the five operator properties from `IBoardModel` and
  `BoardBaseImpl` and its overrides; rules read `Geometry` / `BoardView`.
  Bear-off checks become loops over the geometry, without `Skip/Take/Any`.
- [ ] `BoardBroker` (`CanMove`, `CanBearOff`, `AllPiecesInHomeRange`) and
  `GetPipCount` / `GetPipeCountForBoard` use the geometry; remove the
  `Func<int, bool>` parameter and Plakoto's `PinnedFields.ToArray()`.
- [ ] Plakoto: pinned-checker check as a loop. Fevga: passed-start and
  furthest-checker checks as loops; the start-field prime check counts with the
  move applied as a delta instead of `CreateShadowMove` (remove it).
- [ ] `GetMoveableCheckerFields` fills a caller buffer instead of returning
  `IEnumerable<int>`; `ResolveMoveSequence` checks membership without LINQ.
- [ ] Replace `ExploreLegalMoveSequences(…, Func<…, bool>)` with a generic
  struct visitor (`TVisitor : struct, IMoveSequenceVisitor`); migrate the Mars
  contact and prime features.
- [ ] `IBoardService.GetLegalMovesAsFlattenedList` is only called by tests and
  the Performance harness: remove it with `ConvertToFlattenedMoves` and
  `GetCombinedMoves` and their tests, unless the server needs it again.
- [ ] Remove dead code: the pass-through overrides in the Backgammon, Tavla and
  Portes services (`EvaluateHittedCheckers`, `HitChecker`,
  `MoveCheckerTo`); move their identical must-enter check in `CanMoveChecker`
  into the base service.
- [ ] Migrate the remaining operator consumers: Mars features
  (`MotherDistance`, `NumbersOfCheckersInFrontOfLastPin`,
  `BlotInStartRangeCount`, `ContactProbability`), the server's
  `GameSessionExtensions`, and the tests (`BoardBaseTests`, the
  `Mock<IBoardModel>` setups in `BoardBrokerTests`, `FevgaBoardTests`,
  `HomeBarServiceTests`, `UniqueMoveSequenceTests`).

Done when: no `Func`/`Predicate` parameter or LINQ lambda remains in board
models, `BoardBroker` and board services on the move-generation path; build
without warnings; fast tests pass; both parity checks report 0 mismatches.

## Phase 3: position key for equality, hashing and dedupe

- [ ] `BoardBaseImpl` gets `PositionKeyLength` and `WritePositionKey(Span<int>)`:
  fields, pinned fields (Plakoto), bar counts, bear-off counts, cube value and
  owner (Backgammon).
- [ ] `Equals`: same model type, keys compared as spans (`stackalloc`,
  `SequenceEqual`). `GetHashCode`: `HashCode.AddBytes` over the key bytes plus
  the modus. Remove `EqualsVariantState`, `AddVariantStateHash` and
  `AddArrayHash`. (Hash values change; no code iterates hash containers keyed
  by boards, only lookups, so no order depends on them.)
- [ ] Move `ReplyPositionIndex` into the engine as `PositionIndex` with an
  optional tag slot in the key; `GammonX.Mars.NN` uses it via
  `InternalsVisibleTo`. Move its tests along.

Done when: `BoardEqualityTests`, `BoardPositionSnapshotTests` and the Mars
reply-dedupe tests pass unchanged in meaning; build without warnings; both
parity checks report 0 mismatches.

## Phase 4: allocation-free dedupe in move generation

- [ ] `seen`: one `PositionIndex` with the dice use (`All`/`Highest`/`Partial`)
  as tag. `repeatedStates`: one `PositionIndex` with the number of remaining
  dice as tag. Both are rented per call and cleared, not reallocated.
- [ ] Remove the snapshot calls and the then-unused `EvaluationMetrics` stages
  `GenerationClone` and `TraversalSnapshot` with the tests and the benchmark
  assertions that only check them; keep `RecordReusedState` and
  `RecordSequences`.

Done when: steady-state `GetUniqueLegalMoveSequences` allocates nothing for
dedupe (allocation test with a warm call), cancellation tests pass, build
without warnings, both parity checks report 0 mismatches.

## Phase 5: allocation-free traversal

- [ ] Internal search step/undo: applies the move without re-validation and
  pushes an undo struct (from, to, hit field, bar change, pin/unpin changes,
  bear-off) onto a rented stack; undo restores exactly these deltas. Plakoto's
  pin and re-pin and Fevga's bar entry are covered by the parity check and by
  targeted round-trip tests (step then undo restores the position key).
- [ ] Mars reply and candidate application (`TwoPlySearchEvaluator`,
  `BaseFeatureEvalServiceImpl`) uses the history-free apply/undo through
  `InternalsVisibleTo`; the boards it works on are clones, so no caller reads
  their history.
- [ ] Cheap history events for the public `MoveCheckerTo` / `UndoMove`: one
  move event value storing from/to directly (no `Tuple` array, `Select` or
  `params` array), and `UndoMove` reads the hit field through a typed internal
  accessor instead of `GetValue()`, which allocates a `Tuple`.
- [ ] Moves per die into rented per-depth buffers of `(From, To)` structs;
  current moves and used dice as buffers; `MoveSequenceModel` and `MoveModel`
  are created only for kept results.
- [ ] Sorted rolls without `ToList`; `FilterSequencesByDiceRules` plus the
  sequence dedupe as one order-preserving pass instead of `Where/ToList`,
  `ToHashSet`, `ToArray`.
- [ ] `GetLegalMoveSequences` and the `ExploreLegalMoveSequences` visitor use
  the same step/undo (the Mars contact and prime features run it 42 times per
  position).

Done when: per-call allocations are only the result array and the kept
sequences; build without warnings; fast tests pass; both parity checks report
0 mismatches.

## Phase 6: verification, measurement, documentation

- [ ] Run `nn movegen-parity --check` and `nn feature-parity --check`; run the
  fast suite.
- [ ] Repeat the Phase 0 measurement: allocations per source, 2-ply wall/CPU
  pinned to CPUs 2–9 and in the container, paired rounds against `main`.
- [ ] Record the results in the measurement doc; update the Performance README
  and AGENTS.md (solution overview: geometry and position index now live in
  `GammonX.Engine`).
- [ ] Ask before running the full suite (LOCAL and DISTRIBUTED); the server
  uses the changed engine API.
- [ ] Remove this POC file once its content is migrated.

Done when: parity proven, measurements documented, fast suite green, full
suite run after approval.

## Results

### Phase 0 (2026-12-08, `main` at `6cf58d7`)

Parity references (git-ignored, in `out/parity/`):

| Reference | Lines | Size | Write / check time |
|---|---:|---:|---|
| `movegen-main.txt`, 1,000 positions per modus (8–11 games each, with bear-off, bar/reserve and pinned positions) | 215,000 | 160 MB | 2:05 / 2:03 min, 0 mismatches against itself |
| `feature-main.txt`, 2,000 positions per modus | 20,000 | 66 MB | 3 s / 12 s, 0 mismatches |

Board 1, 2-ply Expert, ONNX, roll 2-2, 131 root candidates, 2,752 move
generations (247,078 raw → 104,422 unique sequences), 96,948 predictions:

| Host | Wall median | CPU median | Allocated | gen0 / gen1 per eval |
|---|---:|---:|---:|---:|
| CPUs 2–9 (`GAMMONX_PERF_AFFINITY=3FC`), 2 processes × 20 iterations | 1,328 / 1,329 ms | 1,359 ms | 352.7 MB | 28 / 0.15 |
| Container `--cpus=0.25 --memory=500m`, 2 rounds × 10 iterations | 50.2 / 40.0 s | 12.6 / 10.0 s | 352.7 MB | 28 / 7.5 |

The container runs on the slow cores of the Docker Desktop VM (wall ≈ CPU /
0.25) and its two rounds differ by 20 %, so only paired, alternating container
rounds of the same session are comparable; allocations and GC counts are
exact.
The root move generation alone (`nn engine --board 1`, 200 iterations) takes
0.318 ms and allocates 328 KB.

Exact stage bytes per evaluation: `MoveGeneration` 243.3 MB, of which
`GenerationClone` (terminal snapshots) 59.3 MB and `TraversalSnapshot` (doubles)
27.5 MB. Sampled allocations by type, grouped by source (349 MB per evaluation,
all threads):

| Source | MB per eval | Share |
|---|---:|---:|
| History events: `Tuple<int,int>[]`, `Select` iterator, `HistoryEventImpl`, `Tuple<int,int>`, `MoveEventValueImpl`, `HitEventValueImpl` | 132.6 | 38 % |
| Move lists: `MoveModel`, `MoveModel[]` (list buffers and `params` arrays), `List<MoveModel>`, `List<int>`, boxed enumerators | 78.9 | 23 % |
| Snapshots: board, empty history and its stack, two operator delegates per board instance, hash-set entries | 58.7 | 17 % |
| `int[]`: snapshot fields and list buffers | 33.1 | 9 % |
| Results and final filtering: `MoveSequenceModel`, arrays, hash-set entries | 20.7 | 6 % |
| Other: Mars features, inference, runtime | 25.4 | 7 % |

Findings:

- History events are the largest source. About 109 MB of the 352 MB lie
  outside `MoveGeneration`, mostly history events and `MoveModel` arrays of the
  2-ply reply application in Mars; see the Phase 0 decision on Phase 5.
- `BoardBaseImpl` allocates two delegates per instance (`RecoverRollOperator`,
  `IsInHomeOperator`) in its constructor, so every snapshot carries them;
  Phase 2 removes them.
- Per-read delegates (`CanBearOffOperator`, `IsInStartOperator`) and LINQ in the
  rule checks do not show among the 40 largest types; their cost is CPU
  (invocations), not allocation volume.

## Open issues

- Phase 0 fast suite: every project passes except 39 tests of
  `GammonX.Server.Tests` (`MatchesControllerTests` and several `Hubs`
  integration tests). The local `GammonX.Server/.env.local` sets
  `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED`, so these in-process tests call the
  distributed cache endpoint, which is not running, and time out after 3 s.
  An environment variable does not override the file. Unrelated to this
  branch (Phase 0 changes no assembly that `GammonX.Server.Tests` references),
  but these tests break the "independent of the environment" rule for
  dedicated test projects. From Phase 2 on the server consumes the changed
  engine API, so its tests must run with `LOCAL`.
