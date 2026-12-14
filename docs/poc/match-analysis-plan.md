# Match Analysis: Implementation Plan

Implementation plan for the match analysis specified in
[`docs/match-analysis.md`](../match-analysis.md). The story and its review
(rounds 1–3) were merged into that doc in phase 0 and removed from `docs/poc/`.

- **Target:** all phases are implemented on the current branch
  `match.game.analysis`. One PR against `main` is published once all phases
  are finished.
- **"Done"** follows AGENTS.md: the build has no warnings and the affected fast
  tests pass. The integration test areas and the full suite run only with
  approval.
- **Decisions:** every decision taken while implementing goes into
  [Decision log](#decision-log).

## Scope summary

| Item | Decision |
| --- | --- |
| Variants / game modi | Backgammon, Tavla, Tavli (Portes, Plakoto, Fevga) from iteration 1 |
| Match types | 5- and 7-point matches graded in MWC → EMG; cash games graded in cubeless money equity; no EMG and no cube stats for cash games |
| Reference strength | 2-ply, configurable; 1-ply is the fallback; selective 2-ply is out of scope |
| Latency | 2–4 s per analysed game (target, to be measured in phase 4) |
| Visibility | participants only: own decisions in full, opponent as aggregates |
| After each game | quick summary (aggregates) in all modi; rating change only after the match |
| Persisted stats | summaries only, keyed by the existing `Variant#Type#Modus`; Tavli mixes its three modi |
| Cube | owner and perspective fixed; errors sized by cubeless MET values (approximation); cubeful equity is a TODO; no Crawford |
| Cubeless variants | current Kazaross-XG2 MET plus a TODO to replace it |
| Bots | Easy/Medium are treated like every other opponent; cash cube play stays DMP |
| Compute | Mars on EC2 (2–3 burst vCPUs) with a separate analysis concurrency limit, start: 1 game at a time |

## Architecture

```text
MAT (in-memory at game end | stored history)
   │
   ▼  GammonX.Engine   ── Analysis replay: MAT → decision records
   │
   ▼  GammonX.Server   ── AnalysisController, AnalysisWorker, MarsAnalysisClient, IAnalysisCache
   │        │ HTTP (own timeout)
   │        ▼
   │   GammonX.Mars.Server  POST /api/analysis/game  (concurrency limiter)
   │        │
   │        ▼  GammonX.Mars.NN  ── GameAnalyzer: candidates, grading, luck, summaries
   │
   ▼  SQS ANALYSIS_COMPLETED → GammonX.Lambda → GammonX.DynamoDb (summary items, stats)
```

- Contracts shared by the server, Mars and Lambda live in `GammonX.Models`
  (`GammonX.Models.Contracts`). That covers the request, the per-decision
  result, the game/match summary and the analysis version.
- The replay uses only MAT text. The in-memory game history at game end is
  serialized with `GameHistoryImpl.ToString()` and parsed again. This way
  stored and live analyses share one code path.

---

## Phase 0: Story and documentation baseline

- [x] Story lines updated (done during review round 3).
- [x] Create `docs/match-analysis.md` as the canonical doc and integrate into it:
  - from the story (former `docs/poc/match-analysis.md`): goal, scope (variants,
    modi, match types), history analysis, after-game/after-match analysis,
    iterations, the stats to show, and the outlook;
  - from the review (former `docs/poc/match-analysis-review.md`): the decisions
    (the scope summary of this plan) and the definitions confirmed in R2.4
    (decision, classes, thresholds, error rate, luck and luck factor, equity
    basis per match type), plus the version string;
  - known limitations, kept as explicit future work: cubeless MET
    approximation, no cubeful equity, no Crawford rule, DMP bot cube in cash
    games.
  - Leave out the Q&A history and the code inventory of the review. They
    describe the pre-implementation state.
  - Later phases add the endpoints, the configuration and the persistence.
- [x] Remove `docs/poc/match-analysis.md` and `docs/poc/match-analysis-review.md`.
      Point the links in this plan to `docs/match-analysis.md`.
- [x] Link the new doc from `AGENTS.md` (Documentation list).

**Done when:** `docs/match-analysis.md` contains the story and the decisions,
both poc files are deleted, no file other than this plan refers to them
(`grep -rl "match-analysis-review\|poc/match-analysis.md" --exclude=match-analysis-plan.md`),
and `git diff --check` is clean.

## Phase 1: Replay (GammonX.Engine)

- [x] `GammonX.Engine.Analysis` (new subnamespace):
      `IMatchReplayService` / `MatchReplayService`.
  - Input: `IParsedMatchHistory` + `int? matchLength` (`null` = money play),
    or `IParsedGameHistory` + `GameReplayContext` (match length, points of
    both players before the game). The match score of each game is derived
    from the preceding games. The variant and type are not needed: the modus
    is part of every game history. The match MAT `Length` is the number of
    games, not the match length.
  - Output per game (`GameReplay`): ordered `CheckerDecisionRecord` and
    `CubeDecisionRecord`, plus the final board.
    - Checker decision: pre-move board contract, dice, played sequence, side,
      turn index, cube state, score, number of distinct legal results,
      `IsForced` (at most one distinct result). Every roll is recorded,
      including rolls without a choice, because luck needs every roll.
    - Cube decision: pre-roll board, cube value/owner and score before the
      action, action (no double / double / take / pass).
  - "No double" decisions are derived for every pre-roll position with cube
    access, in every Backgammon game (cash included; the analysis filters
    them). Hits are reproduced by the replay.
- [x] Group single-checker `Move` events into one played sequence per `Roll`.
- [x] Map MAT `from/to` notation to engine indices for all five modi: the MAT
      parser already maps them; the replay applies them with `MoveCheckerTo`.
- [x] Reject histories that cannot have been played: illegal moves, a final
      turn position outside the legal results (for example unused dice), cube
      actions without access, out of order or in modi without a cube
      (`InvalidDataException`).
- [x] `IParsedGameHistory` exposes `Id`, `Player1Id` and `Player2Id`.
- [x] Fix the inverted `IDoublingCubeModel.DoublingCubeOwner` XML doc
      (`true` = white owns the cube, as the code and `PositionKey` use it).
- [x] Tests (`GammonX.Engine.Tests/Analysis/MatchReplayServiceTests`, 18
      tests). Recorded fixtures are linked from `GammonX.Models.Tests/Data`.
  - parity: the recorded Backgammon/Portes/Plakoto/Fevga games replay to their
    recorded points;
  - seeded self-play for all five modi (Tavla has no recorded fixture):
    same final position and the same distinct-result counts and forced flags;
  - cube decision derivation (owner, value, access) and the score per game;
  - rejected illegal histories.

**Done when:** the replay works for all five modi, the parity tests pass, and
`GammonX.Engine.Tests` is green.

## Phase 2: Mars evaluation fixes (bot and analysis share them)

- [x] **Score-aware candidate ranking.**
  - Optional `pointsAwayPlayer` and `pointsAwayOpp` on `EvalMoveRequestContract`
    and `FeatureEvalOptions`; omitted from the JSON when null. The match
    length is not needed, because the MET only uses the away scores.
  - With a score, the candidates of `EvalMoveSequencesAsync` and
    `EvalMoveSequenceCandidatesAsync` are ranked by MWC
    (`FinalEvalResultModel.MatchEquity`). Without a score (cash, training),
    the cubeless money ranking is unchanged. Only one of the two scores →
    `ArgumentException`.
  - Candidates without outcome probabilities (a draw) map their cubeless
    equity linearly between losing and winning a single game.
  - `MarsBotService.GetNextMovesAsync` sends the score only for 5/7-point
    matches.
  - `// TODO` at the MET use for Tavla/Tavli
    (`BaseFeatureEvalServiceImpl.CalculateMatchEquity`).
- [x] **Cube owner.** The bot already sends the owner in the board contract
      (`doublingCubeOwner`). `EvalCubeAsync` now returns `NoDouble` when
      `CanOfferDoublingCube` is false.
- [x] **Cube perspective.** The TODO is resolved.
  - The offer is evaluated with the player on roll: the opponent's
    after-state, inverted (`GameOutcomeModel.InvertPerspective`).
  - The take/pass response is evaluated with the opponent on roll: the
    player's own after-state.
  - Both after-states use turn − 1. The two single-row predictions run
    concurrently and are batched by the inference worker.
- [x] **Cube values.** `EvalCubeAsync` returns a `CubeEvalResultModel`
      (actions plus the MWC values no double, double/take, double/pass, take
      and pass), with a `// TODO` for cubeful equity. The HTTP
      `CubeEvalPayload` stays actions-only: the analysis evaluates in-process.
- [x] Tests:
  - `GammonX.Mars.NN.Tests/Services/DefaultFeatureEvalServiceTests`:
    - the offer and the response use the correct perspective (both colours);
    - no double without cube access;
    - MWC ranking at 1-away vs. money ranking;
    - a one-sided score is rejected.
  - `GammonX.Server.Tests/Bot/Mars/MarsBotServiceTests`: the score is sent
    only in 5/7-point matches.
  - Existing cube call sites were adapted to the result model.
- [x] **Cube efficiency** (added after phase 3).
  - The corrected perspective exposed that a cubeless model doubles whenever
    the player is slightly ahead: `BotAcceptsEarlyDouble` doubled at about
    51 %.
  - `CubefulEquityCalculator` blends the dead-cube equity with a fully live
    cube (Janowski, x = 0.68). Its take and cash points come from the MET,
    and its ownership-aware cash windows replace the cubeless no double,
    double/take and take values for the bot and the analysis.
  - Documented in `docs/match-analysis.md#cube-equity-cube-efficiency`.
- [x] ~~Bot validation tournament~~ skipped (user decision): Mars.Training
      only plays cash games, where the move ranking is unchanged. The
      score-aware ranking only affects 5/7-point matches.

**Done when:** the tests above pass and cash-game move selection is unchanged
(regression test). The tournament is skipped (see decision 19).

## Phase 3: Analysis core (GammonX.Mars.NN)

- [x] `GammonX.Mars.NN.Analysis`: `GameAnalyzer` (takes a `GameReplay` and an
      eval-service resolver per modus) with `AnalysisOptions`:
      - reference depth (2-ply default, 1-ply fallback) and thresholds;
      - per-modus overrides (`DecisionThresholds`);
      - top-candidate count, degree of parallelism and net names.
  - **Checker decisions:**
    - all distinct candidates are evaluated at the reference depth; the
      played move is matched by its resulting position;
    - loss = best − played;
    - classes Best/Good/Error/Blunder at 0.02/0.08 EMG;
    - Brilliant = best, ≥ 0.08 ahead of the second-best, and not the 1-ply
      first choice (2-ply reference only);
    - the result keeps the top N candidates plus the played move.
  - **Cube decision relevance:** actual doubles and every response count. A
    correct "no double" counts only when doubling is within `CloseCube`
    (0.08 EMG).
  - **Cube decisions** (5/7-point Backgammon only; cash cube decisions are
    skipped): the played action is graded against the best of no double vs.
    min(double/take, double/pass), or take vs. pass.
  - **Equity basis:** MWC → EMG (`ΔEMG = 2 × ΔMWC / (MWC_win − MWC_lose)`)
    for 5/7-point matches; cubeless money equity for cash games.
  - **Luck per turn:** 1-ply best play of the actual roll minus the weighted
    mean over the 21 rolls. A roll without a legal move keeps the position.
    Cash luck is divided by 2.
  - **Summaries** (`PlayerAnalysisSummaryContract` in `GammonX.Models`, so the
    game server can combine games without Mars.NN): class counts (checker,
    cube), equity loss, MWC loss (null for cash), error rates, luck, opponent
    luck, luck factor and `Combine`.
- [x] Analysis version: `{modus}:{net name}/{1ply|2ply}/{thresholds version}`
      (`AnalysisOptions.CreateVersion`); the host supplies the net names
      (phase 4).
- [x] Tests:
  - `GammonX.Mars.NN.Tests/Analysis` (pip-count stub net): hit vs. no-hit
    grading, MWC → EMG, luck sign, forced rolls not counted, summary counts
    and luck, cube grading, cash cube skipped, 2-ply determinism, thresholds;
  - `GammonX.Models.Tests/Contracts/PlayerAnalysisSummaryContractTests`:
    error rates, luck factor, `Combine`.
- [x] The recorded Backgammon, Portes, Plakoto and Fevga games are analysed
      end to end (Tavla has no recorded fixture; its evaluation service is
      the one Backgammon and Portes use).

## Phase 4: Mars.Server endpoint, limiter, measurement

- [x] `POST /api/analysis/game` in a new Mars `AnalysisController`.
  - Request (`AnalyzeGameRequestContract`, in `GammonX.Models`): `history`
    is the base64 GZip MAT text of one game (the binary encoding of the
    stored history items, about 1–1.3 KB per game), plus `matchLength` (null
    = cash) and the score before the game.
  - Response (`GameAnalysisPayload`): version, both player summaries, and
    per-decision results.
    - Checker decisions: dice, luck, top candidates.
    - Cube decisions: action, best action, cube equities.
    - Null fields are omitted. Positions are not returned; they are reproduced
      by replay.
  - Decoding and replay run before a slot is taken, so invalid histories
    answer 400 at once.
- [x] `POST /api/analysis/match` (added): analyses every game of a stored
      match history (base64 GZip MAT of the whole match).
  - The scores come from `ReplayMatch`.
  - The response holds the per-game payloads plus both players' combined
    summaries (`MatchAnalysisPayload`).
  - Each game takes its own slot (decision 27).
- [x] Concurrency limiter (`AnalysisLimiter`, `SemaphoreSlim`): only the
      analysis endpoint takes a slot. When no slot is free within the queue
      timeout, it answers `503` with `Retry-After`.
- [x] Configuration (section `ANALYSIS`, defaults in code):
      `MAX_CONCURRENT_GAMES=1`, `MAX_DEGREE_OF_PARALLELISM=2`,
      `SEARCH_DEPTH=TwoPly`, `QUEUE_TIMEOUT_SECONDS=30`,
      `TOP_CANDIDATE_COUNT=5`.
  - Documented in `docs/match-analysis.md` and `terraform-updates.md`.
  - Listed in the Mars `.env` template and `.env.local` with the default
    values. DotNetEnv loads them into process variables, so the endpoint
    tests override the options with `PostConfigure` instead of settings.
- [x] The net names for the analysis version come from the embedded ONNX
      metadata (`BatchedNeuralEvalService.Metadata`).
- [x] Endpoint tests in `GammonX.Mars.Server.Tests/Controllers/AnalysisControllerTests`
      (real nets at 1-ply): analysis of a compressed history, undecodable
      and illegal histories → 400, busy → 503 with `Retry-After`.
- [x] `nn analysis` stage in `GammonX.Server.Performance`:
  - plays seeded 1-ply self-play games per modus;
  - analyses them at 1-ply and 2-ply;
  - reports wall/CPU time, decisions and the history size.
- [x] Measurement: `nn analysis` (Release, ONNX, CPUs 2–9) with
      `--parallelism 2` and 3.
  - 1-ply: 0.3–1.0 s per game.
  - 2-ply: 3.5–4.2 s for Backgammon/Tavla/Portes, 12–16 s for
    Plakoto/Fevga.
  - Recorded in `docs/match-analysis.md#performance`.
- [x] Default depth: 1-ply (`ANALYSIS__SEARCH_DEPTH=OnePly`); 2-ply stays
      configurable (decision 26).
- [x] Match benchmark `nn analysis-match` (7-point self-play matches).
  - 1-ply: 2.6–4.1 s per match (5–12 games).
  - 2-ply: about 45 s per match.
  - Recorded in `docs/match-analysis.md#performance`.

**Done when:** the endpoint and limiter tests pass, the measurement is
recorded, and the default ply is decided.

## Phase 5: Storage and storage APIs (prerequisites for iteration 1)

- [x] **Match listing** (no new index): `GET /players/{id}/matches?limit=&cursor=`
      (`GetPlayerMatchesHandler`).
  - Queries `GSI1` (`MATCH#` prefix) and orders by `EndedAt`, then match id,
    newest first. Pages in memory: `limit` 20 by default, at most 100.
  - The cursor is 48 hex digits (end-time ticks + match id), URL-safe and
    sorting like the order (decision 29).
  - No projection expression: the generic GSI query has none, and adding one
    would need a new repository method (decision 28). The read cost is
    documented.
- [x] **History read:** `GET /matches/{id}/history` (`GetMatchHistoryHandler`).
  - Returns the stored GZip MAT as base64 (`MatchHistoryResponseContract`),
    ready for `POST /api/analysis/match`; `Found = false` if none is stored
    (decision 30).
  - Wired into `LambdaFunctionFactory`, `Startup`, `IRepositoryClient`,
    `ApiGatewayClient` and `SimpleRepositoryClient` (with
    `GetPlayerMatchesAsync`).
- [x] **Rating change per match.**
  - `RatingPeriodItem.PostMatchRating` / `PostMatchRatingDeviation` are set in
    `CalculateRating` and committed with the rating transaction. They are
    stored as `NULL` when absent; missing attributes read as null.
  - `GetPlayerRatingHandler`: `RatingChange = PostMatchRating − PlayerRating`
    of the period. It is null for older periods (no migration).
  - The comments of `EventMatchStatePayload.RatingUrl` are updated.
- [x] `docs/dynamodb-storage-table.md`:
  - rating change URL, rating period fields, listing and history access
    patterns;
  - the garbled Rating Period / Player Rating / history section is fixed; the
    history binary notes moved under the history items.
- [x] `terraform-updates.md`: the two API Gateway routes and the
      `execute-api:Invoke` permission.
- [x] Tests:
  - `GammonX.DynamoDb.Tests`: post-match rating round trip (value, `NULL`,
    missing attribute) and post-match rating from the rating calculation;
  - `GammonX.Lambda.Tests`:
    - rating change from the period (independent of the current rating,
      null for legacy periods);
    - paging newest first across pages, including equal end times;
    - invalid limit and cursor;
    - history found and not found;
    - route resolution.
- [ ] Integration area `DynamoDb` / `Lambda` against DynamoDB Local (approval
      needed; not run).

**Done when:** the routes work in fast tests, the docs are updated, and the
build is clean.

## Phase 6: Iteration 1, on-demand analysis (GammonX.Server)

- [x] `IMatchAnalysisClient` (version + match analysis), so another neural
      net service can analyse matches; `MatchAnalysisService` depends on the
      interface only (decision #39).
- [x] `MarsAnalysisClient : IMatchAnalysisClient`: its own named `HttpClient` with
      `BOT_SERVICE__ANALYSIS_TIMEOUT_SECONDS` (default 120 s, separate from the
      bot timeout); no retries. `503` becomes `AnalysisUnavailableException`
      with the Mars `Retry-After`; `400` becomes `InvalidDataException`.
- [x] Mars `GET /api/analysis/version`: the versions of all game modi, joined;
      the game server keeps it for 5 minutes (decision #35).
- [x] `IAnalysisCache`, keyed by `(matchId, analysisVersion)`, 24 h; it holds
      both players' analysis (decision #36).
  - LOCAL: `LocalAnalysisCache`, in memory, at most 100 matches.
  - DISTRIBUTED: `DistAnalysisCache` through the new `POST /analysis/{get|put}`
    Lambda routes (`AnalysisHandler`, `AnalysisCacheRepository`):
    `PK = ANALYSIS#{matchId:N}`, `SK = VERSION#{sha256}`, GZip JSON, `Ttl`.
- [x] `GET /matches/{id}/history` also returns the match context: variant,
      modus, type, players and their rating change (decision #32).
- [x] Storage requests are SigV4-signed with `REPOSITORY__REGION`, because the
      history route is `AWS_IAM` (decision #38).
- [x] `AnalysisController` (authenticated; `playerId` query parameter checked
      against the token, decision #33; a non-participant gets `403`):
  - no listing route: the client reads its matches directly from the Lambda
    (`GET /players/{id}/matches`), like its games (decision #31);
  - `GET api/analysis/matches/{matchId}` returns `MatchAnalysisViewPayload`:
    both players' summaries, their rating changes and per-game summaries
    (decision #37);
  - `GET api/analysis/matches/{matchId}/games/{gameId}` returns the game with
    the caller's decisions only;
  - flow: history and context → participant check → version → cache →
    otherwise a background run (`MatchAnalysisService`, decision #34);
  - `202 ANALYSIS_PENDING` with `Retry-After: 2` while it runs;
    `404 NO_HISTORY`, `404 GAME_NOT_FOUND`, `422 INVALID_HISTORY`,
    `503 ANALYSIS_UNAVAILABLE` with `Retry-After`.
  - `IsCaller` moved to `HttpContextExtensions`, shared with
    `MatchesController`.
- [x] Tests:
  - `GammonX.Server.Tests/Controllers/AnalysisControllerTests` with stubbed
    Mars and repository: participant check, no history, pending → ready →
    cached, opponent decisions hidden, unknown game, failures reported once;
  - `GammonX.Server.Tests/Analysis/DistAnalysisCacheTests`: compressed round
    trip, failing API is a miss;
  - `GammonX.DynamoDb.Tests/Repository/AnalysisCacheRepositoryTests`: put/get,
    expiry, version keys, invalid puts, size limit;
  - `GammonX.Lambda.Tests`: history context and rating change, analysis
    route resolution;
  - `GammonX.Mars.Server.Tests`: version endpoint.
- [x] Docs: `match-analysis.md` (game server API, version endpoint,
      limitation), `dynamodb-cache-table.md`, `dynamodb-storage-table.md`,
      `terraform-updates.md`, README.
- [x] Integration areas with `GAME_SERVICE__CACHE_TYPE=LOCAL` (2026-12-13):
  - new `GammonX.Integration.Tests/Lambda/Gateway/GetMatchHistoryHandlerTests`:
    stored match items, history and rating period read back through the
    handler (players, context, rating change);
  - `DynamoDb`: 21 passed; `Lambda`: 26 passed;
  - `Server`: 122 passed, 6 skipped (existing skips), 3 failed:
    `BotServiceTests.MarsCanPlayAgainstWildBg` cannot reach wildbg, whose
    image no longer builds (a Rust dependency needs a newer `rustc` than
    1.89.0); unrelated to this change.
- [ ] Integration area `Distributed` (needs `GAME_SERVICE__CACHE_TYPE=DISTRIBUTED`;
      not run).

**Done when:** the controller tests pass, the endpoints are documented in
`docs/match-analysis.md`, and the build is clean.

> **Paused after Phase 6 (2026-12-13).** A client proof of concept comes
> next: it opens a match from the history and runs the on-demand analysis
> (`GET api/analysis/matches/{matchId}` and `.../games/{gameId}`). Phase 7
> starts only after that.

## Phase 7: Iteration 2, after-game and after-match analysis

- [x] `AnalysisWorker`: a hosted background service with a bounded channel.
  - At `GameEndedEvent` and `MatchEndedEvent`, it enqueues the completed
    game's in-memory MAT and match context.
  - The result goes into `IAnalysisCache`, so every instance can serve it
    (DISTRIBUTED).
- [x] `EventMatchStatePayload` returns a player-specific `analysisUrl` for
      game- and match-ended events.
  - The game link returns only aggregates, in all modi.
  - The match link returns the match summary and can wait for history to be
    published. Ranked match-end events keep `ratingUrl` for independent
    rating polling.
- [x] Polling can recover a lost job from the live session, or use the Phase 6
      stored-history path after the session retires.
- [x] Update `docs/matchmaking-lobby.md` / `docs/match-analysis.md` with the
      event payload field and the lifecycle.
- [x] Verified both end events, worker execution and recovery, and the shared
      cache API in fast tests. The solution builds with zero warnings, and
      the fast suite passed with 3,644 tests and five skips (2026-12-14).
- [ ] Container-backed distributed verification was not run.
- [x] Use explicit match and game method names throughout the analysis cache
      and its callers. Read missing `OpponentPoints` as `null` on the existing
      match item without an additional query. Verified with a zero-warning
      build and a sequential fast run with 3,649 passed and five skipped.
- [x] Reuse cached game analyses when the match analysis is missing. Rebuild
      the match totals from the games in round order and analyse any misses
      with the original pre-game match score. Verified a fully cached match,
      a partial cache hit and the score before a selected game. The fast
      suite passed with 3,652 tests and five skips.
- [x] Queue the final game before publishing `MatchEndedEvent` and let the
      match analysis reuse an outstanding game job on the same server. The
      solution built with zero warnings and all 13 focused tests passed.
- [ ] The full fast run and server rerun each failed in an existing Tavli
      `MatchSessionReturnsProperHistory` case while starting the next round.

**Done when:** game/match end events carry `analysisUrl`, the worker tests
pass, and the build is clean.

## Phase 8: Iteration 3, persisted analysis stats

- [ ] New `WorkQueueType.AnalysisCompleted` (`ANALYSIS_COMPLETED`) with a
      queue URL environment variable.
  - At match end, after all game analyses are done, the server enqueues one
    work item.
  - Content: per-player match summary + `analysisVersion`.
- [ ] Lambda `AnalysisCompletedHandler`:
  - writes an `AnalysisSummary` item per player (`MATCH#<MatchId>`,
    `ANALYSIS#<PlayerId>`), idempotently;
  - then recomputes the analysis attributes of `PlayerStatsItem`
    (`STATS#<Variant>#<Type>#<Modus>`), weighted by decision count
    (`StatsAggregator.WeightedAverage`).
- [ ] New `PlayerStatsItem` attributes:
  - `AnalysedMatches`, `Decisions`, `ErrorRate`, `CubeErrorRate`;
  - class counts, `AvgLuckFactor`, `AvgEmgLoss` (not for cash).
- [ ] Update the docs (`dynamodb-storage-table.md`, `match-analysis.md`) and
      `terraform-updates.md` (queue, Lambda trigger).
- [ ] Tests: the handler with a mocked DynamoDB (idempotency, weighted
      aggregation, cash without EMG/cube), and the item factories.

**Done when:** the stats are updated from analysis summaries in fast tests,
the docs are updated, and the build is clean.

## Phase 9 (optional): Backfill

- [ ] A one-off command (Lambda or console) that pages through stored match
      histories without an `AnalysisSummary`. It analyses them through Mars
      under the same concurrency limit and enqueues `ANALYSIS_COMPLETED`.
- [ ] It runs only with approval, outside peak hours.

**Done when:** a dry run on DynamoDB Local reports the counts, and a real run
fills the summaries.

---

## Open follow-ups (not in this plan)

- Cubeful cube equity (for example Janowski) instead of the cubeless MET
  approximation.
- A cubeless MET per Tavla/Tavli modus.
- The Crawford rule.
- Selective 2-ply (top k) for analysis.
- Blunder database / training cards (story outlook).
- Side finding from the review: the garbled section in
  `docs/dynamodb-storage-table.md` is fixed in phase 5.

## Decision log

Decisions taken while writing this plan; confirm or adjust them.

| # | Decision | Reason |
| --- | --- | --- |
| 1 | Replay always goes through MAT text, also for in-memory histories | one code path for stored and live analyses |
| 2 | The concurrency limit lives in Mars.Server (1 game, parallelism 2 within a game) and answers `503 Retry-After` when full | Mars shares the host with the bot; leaves ≥ 1 vCPU for bot moves |
| 3 | Separate analysis HTTP client and timeout on the game server | the 5 s bot timeout is too short for 2-ply analysis |
| 4 | Pull pattern (`analysisUrl` + `202` polling), like `ratingUrl` | consistent with the existing client flow; no new SignalR events |
| 5 | Cache: in-memory (LOCAL) / cache table with `Ttl` 24 h (DISTRIBUTED), keyed by `(matchId, analysisVersion)` | per-decision results are recomputable; a net promotion invalidates them |
| 6 | Persisted summary as a separate `ANALYSIS#<PlayerId>` item, not on `MatchItem` | keeps `MatchItem` writes unchanged and the summary idempotent per player |
| 7 | Rating periods without `PostMatchRating` return a null change; no migration | AGENTS.md: no backward compatibility without request |
| 8 | Same thresholds for all modi at the start, configurable per modus | the story asks to "start with some values" |
| 9 | Match listing uses the existing `GSI1` and `EndedAt`, sorted and paged in memory; no new index | user decision; the read cost grows with the player's match count |
| 10 | All phases on `match.game.analysis`, one PR after the last phase | user decision |
| 11 | Story and review are merged into `docs/match-analysis.md` and removed from `docs/poc/` | user decision; one canonical doc |
| 12 | Luck factor is `clamp(50 + 100 × netLuck, 0, 100)` instead of the `50 + 50 × netLuck` confirmed in review R2.4 | correction: only the new factor maps "dice alone carried the player from 50 % to a win" (net luck +0.5 MWC) to 100 %, as R2.4 described it |
| 13 | `docs/match-analysis.md` does not link this plan | AGENTS.md: documentation must not relate to `docs/poc/` |
| 14 | The replay rejects illegal histories with `InvalidDataException` instead of skipping them | a decision that cannot be matched to a legal result cannot be graded; wrong grades are worse than a failed analysis |
| 15 | The replay records every roll and every cube-access position; relevance filtering (forced moves, cash cube, trivial "no double") belongs to the analysis | the replay stays a faithful record; luck needs all rolls |
| 16 | The cube MWC values stay out of the HTTP cube payload | the analysis runs in-process in Mars.NN; nothing would read them over HTTP |
| 17 | The cube evaluation runs two concurrent single-row predictions (both perspectives) instead of one | the endpoint does not know whether it answers an offer or a response; the inference worker batches the two rows |
| 18 | Cube after-states use turn − 1 | the after-state was created by the previous turn; the move evaluation uses the same convention for its own after-states |
| 19 | No Expert-vs-Expert tournament for the score-aware ranking | user decision: Mars.Training only supports cash games, where the ranking is unchanged |
| 20 | Cube values use a constant cube efficiency of 0.68 with MET take points (dead cube, no gammons in the live part) | user decision for option 1; a cube-aware search is out of scope |
| 21 | A correct "no double" counts as a cube decision only when doubling is within 0.08 EMG | trivial early positions would dilute the cube error rate |
| 22 | Player summaries live in `GammonX.Models` (`PlayerAnalysisSummaryContract`) | the game server combines game summaries without referencing Mars.NN |
| 23 | The fast suite runs through `GammonX.FastTests.slnf`, which leaves out `GammonX.Integration.Tests` | user decision; a test-name filter still builds and starts the integration project |
| 24 | `EndGameAndMatchIntegrationTests` and `CommitConflictRetryIntegrationTests` stay in `GammonX.Server.Tests` | user rule: no new references for a move. The integration project would need `Microsoft.AspNetCore.Mvc.Testing` and three linked helpers. |
| 25 | `GammonModelsAgreeAcrossBatchSizes` stays in `GammonX.Mars.NN.TorchSharp.Tests` | user rule: no new references for a move. The performance tests compile into `GammonX.Mars.NN.Tests`, which has no TorchSharp reference. |
| 26 | The analysis defaults to 1-ply | the plan's rule: 2-ply takes more than 4 s per game (Plakoto/Fevga 12–16 s). A third parallel decision gains only 10–15 %. With 1-ply, no move is graded Brilliant. |
| 27 | The match endpoint takes one analysis slot per game, not one for the whole match | a latency-sensitive single-game request (the quick analysis after a game) can run between the games of a long match analysis; a match whose game finds no free slot answers 503 as a whole |
| 28 | The match listing reads full match items, without a projection expression | the generic GSI query has no projection; a new repository method is not worth it for about 20 attributes per item; the cost is documented |
| 29 | The listing cursor is 48 hex digits (end-time ticks + match id) | URL-safe without encoding, and it sorts like the listing order, so the next page is a plain string comparison |
| 30 | `GET /matches/{id}/history` returns `Found = false` instead of `null` for a missing history | the Lambda API maps a null handler result to 500 |
| 31 | The game server has no match listing route; the client reads `GET /players/{id}/matches` directly from the Lambda. `GET /matches/{id}/history` is `AWS_IAM` only (game server) | user decision; the client already reads its games this way. A client-readable history would let anyone with a match id download its full move record and bypass the participant check. The listing shows no analysis state; the client learns it from the analysis route (`200`, `202` or `404 NO_HISTORY`) |
| 32 | `GET /matches/{id}/history` also returns the match context: variant, match modus, match type and both players with their rating change (Ranked only), read from the match items and the rating periods of the match | the MAT holds neither the match length nor the type, the participant check needs the players, and one game-service-only call serves the analysis. The rating change is read fresh on every request, so a rating calculated after the analysis still shows |
| 33 | The analysis routes identify the caller with a `playerId` query parameter checked against the token claim | same rule as `MatchesController`; the development policy accepts anonymous callers |
| 34 | The game server runs an analysis in the background and answers `202` with `Retry-After: 2`. Running analyses are tracked per instance by match and version. A finished run keeps answering for one minute, so both players are served even if caching failed. A failed run is reported to the next poll once (`422 INVALID_HISTORY` or `503 ANALYSIS_UNAVAILABLE`), and the poll after that starts a new run | a 7-point match takes several seconds even at 1-ply, more on the production Mars host. Two instances may analyse the same match twice; the cache keeps that rare |
| 35 | Mars publishes its analysis version at `GET /api/analysis/version` (the versions of all game modi, joined); the game server keeps it for 5 minutes | the version depends on the deployed nets and Mars settings, which the game server cannot know. The cache key needs it before the analysis runs |
| 36 | The cache holds the full Mars match analysis of both players; visibility is applied per response. DISTRIBUTED: GZip JSON in a binary attribute, `PK = ANALYSIS#{matchId:N}`, `SK = VERSION#{sha256(version)}`, TTL 24 h; an analysis above 350 KB compressed is not cached. LOCAL: in-memory, 24 h, at most 100 matches | one cached result serves both players. Its own partition keeps the analysis items away from session queries on `MATCH#`. DynamoDB items are limited to 400 KB |
| 37 | `GET api/analysis/matches/{matchId}` returns `MatchAnalysisViewPayload` (both players' aggregates, rating changes, per-game aggregates without decisions); `.../games/{gameId}` returns the `GameAnalysisPayload` with the caller's decisions only | the opponent is shown as aggregates only; the game view needs the caller's decisions, board and candidates |
| 38 | The game server signs all storage requests with SigV4 when `REPOSITORY__REGION` is set | `GET /matches/{id}/history` is `AWS_IAM` (decision #31); routes without IAM authorization ignore the signature, so one signed client serves all storage routes |
| 39 | The game server reaches the analysis service through `IMatchAnalysisClient`; `MarsAnalysisClient` is the only implementation | user decision: another neural net service could analyse the matches. The interface keeps the Mars contracts (`AnalyzeMatchRequestContract`, `MatchAnalysisPayload`) as the exchange format, and an implementation must change its version whenever its grading changes, because the cache is keyed by it |
