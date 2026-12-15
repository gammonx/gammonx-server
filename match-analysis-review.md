# Quick analysis review and fixes

Reviewed commits `1bcf3a9`, `62ab38d` and `05b8ac3` on `match.game.analysis` against `80aad86`.

## Decisions

- [x] Queue each concluded game so the hub can send events without waiting for Mars. At match end, queue only the final game and reuse the other results. A complete cache requires zero additional Mars analyses.
- [x] Retain recovery for missing, invalid or expired results and analysis version changes. Follow the [polling contract](docs/match-analysis.md#after-a-game-or-match-ends) for retries, visibility and ratings.

## 1. Interrupted turns prevented replay

Replay rejected a resignation immediately after an opening roll of 3 and 1. [Replay](src/GammonX/GammonX.Engine/Analysis/MatchReplayService.cs) now distinguishes this from a malformed completed turn.

- [x] Committed in 71c5c53. Marked interrupted MAT turns, validated legal prefixes and excluded unfinished checker decisions. Six focused tests passed, including real timeout handling.

## 2. Match totals missed points awarded between rounds

In a seven-point match, the first game winner resigned before the next game. The session ended 2 to 7 while the games totalled 2 to 0. [Match history](src/GammonX/GammonX.Server/Models/matchSession/MatchHistoryImpl.cs) now preserves that difference without altering game results.

- [x] Committed in b674e63. MAT records points awarded outside games. Verified the preserved round, match summary and player score projections in 37 focused tests.

## 3. A second resignation could change a cached winner

Two opposite resignations could change the winner under the same game ID. [Allowed commands](src/GammonX/GammonX.Server/ServerCommands.cs) and [result checks](src/GammonX/GammonX.Server/Analysis/MatchEndSnapshot.cs) protect the cached result.

- [x] Committed in e3f252c. Both the command and scoring routine reject repeat results independently of worker timing. Cache reuse and fallback validate the score. The focused match, game, hub and controller checks passed.

## 4. Queue saturation silently dropped games

With a busy worker, the 33rd queued game previously required client recovery. [The worker](src/GammonX/GammonX.Server/Analysis/AnalysisWorker.cs) defers writes without waiting inside the match lease. If the waiting limit is also reached, rejection is explicit and the stored path can recover the miss.

- [x] Committed in f4ced87. Verified a burst of 33 jobs drains without a client poll and match recovery backfills the game cache. Queue wait, deferrals, rejections and misses are measured. The additional 32 waiting writers bound memory during overload.

## 5. Two servers could analyse the same game

An event worker and a concurrent match request could send the same game to Mars. [The coordinator](src/GammonX/GammonX.Server/Analysis/GameAnalysisCoordinator.cs) rechecks shared results after claiming work. Deploy the Lambda [claim routes](docs/dynamodb-cache-table.md#game-analysis-claims) before updating distributed servers.

- [x] Committed in a836b18. Live and stored work share expiring claims. Two workers used one analysis, and the HTTP, DynamoDB condition and Lambda route checks passed.

## 6. The event link depended on stored history

The [event path](src/GammonX/GammonX.Server/Controllers/AnalysisController.cs) now checks the five-minute summary before consulting storage. The server captures final scores, participants and ordered rounds before session retirement. Ratings remain available separately. A missing or expired summary still requires published history.

- [x] Committed in 7ae7202. Verified both players can get decision-free event views, a cold host can read the shared result, and strangers are denied. All 22 focused checks passed. With a Mars stub, both players received HTTP 200 within 36.4 to 71.4 ms of the match event across the two in-process tests.

## 7. Code quality and verification

- [x] Remove trailing whitespace, order members consistently and use XML inheritance documentation for replay. Check the entire range against `80aad86`.
- [x] Verify the .NET 10 solution build with zero warnings and errors.
- [x] All ten fast-test projects passed across the main run and a retry, with 3,670 tests passed and 5 skipped. The parallel run returned a failure after the training host timed out. All 139 training tests passed on a separate project rerun. Docker integration suites and live Mars benchmarks were outside this run.
- [x] Verify the affected relative documentation links. Removed a broken reference to obsolete implementation notes.
