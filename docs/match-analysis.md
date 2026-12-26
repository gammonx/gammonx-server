# Match Analysis

> **Status:** specification. The analysis is being implemented. Sections
> describe the agreed behaviour; endpoints, configuration and persistence are
> added here as they are implemented. Known gaps are listed under
> [Known limitations](#known-limitations).

The match analysis reviews played games and matches. It grades every
decision of both players against the Mars neural nets, and shows errors,
better alternatives, luck and aggregated statistics.

## Scope

| Dimension | Values |
| --- | --- |
| Variants (`MatchVariant`) | Backgammon, Tavla, Tavli |
| Game modi (`GameModus`) | Backgammon, Tavla, Portes, Plakoto, Fevga |
| Match modi (`MatchModus`) | Normal, Ranked, Bot |
| Match types (`MatchType`) | 5-point, 7-point, cash game |

All combinations are analysed. Decisions are graded per `GameModus`, because
a Tavli match mixes Portes, Plakoto and Fevga games.

## Features

### Match history analysis

- A list of the player's past matches, newest first.
- Selecting a match shows the match analysis. It covers the match summary of
  both players and the analysis of each game.
- For the requesting player, each game lists the errors and blunders. Every
  entry shows:
  - the equity loss;
  - the better moves for that board and roll;
  - everything needed to show the board, the played move and the
    alternatives.

### After-game and after-match analysis

- **After every game** (all match modi, including Ranked), a quick analysis
  shows the game summary. It holds aggregates only; its decisions are not
  replayable from there.
- **After the match**, a quick analysis summarizes all games played.
- The **rating change** (Ranked only) is calculated and shown only after the
  match.

### Persisted statistics (planned)

Once all games of a match have been analysed at the same version, store
one summary per player in the existing DynamoDB storage table under
`MATCH#<MatchId>` / `ANALYSIS#<PlayerId>`. Each summary contributes once to
that player's `STATS#<Variant>#<Type>#<Modus>` item. Tavli combines Portes,
Plakoto and Fevga. See [Statistics by period](#statistics-by-period-proposal).

The summary contains totals and the analysis version. Detailed decisions can
be recomputed from match history. The proposed [blunder library](#blunder-library-proposal)
keeps a separate, self-contained copy of selected positions.

### Visibility

Only the two players of a match can open its analysis.

- Each player sees their own decisions in full.
- The opponent is shown as aggregates only.
- Nobody else, for example on a profile page, can open a match's analysis.
- Bot opponents of every level (including Easy and Medium, which
  deliberately play weaker moves) are treated like human opponents.

### Delivery iterations

1. On demand: the analysis is computed when a match is selected in the
   history.
2. After game/match: the analysis is computed when a game or match ends and
   shown to the players right away.
3. Persisted: every match is analysed, and `PlayerStats` gains the analysis
   attributes.
4. Optional: backfill of matches played before iteration 3.
5. Proposed: private blunder library, independent of the optional backfill.

## Definitions

### Equity basis

| Match type | Equity used for grading and luck | EMG | Cube stats |
| --- | --- | --- | --- |
| 5- and 7-point matches | match winning chances (MWC) via the Kazaross-XG2 match equity table, converted to EMG | yes | Backgammon only |
| Cash game | cubeless money equity | no | no |

- A cash game is money play: gammons and backgammons count, and the cube
  multiplies the points.
- **EMG conversion:** `ΔEMG = 2 × ΔMWC / (MWC_win − MWC_lose)`. `MWC_win` and
  `MWC_lose` are the match winning chances after winning or losing a single
  game at the current cube value from the current score
  ([EMG](https://www.bkgm.com/gloss/lookup.cgi?equivalent+to+money+game+equity)).
- Move candidates are ranked score-aware (implemented): by MWC in matches,
  and by cubeless money equity in cash games. The Mars bot sends the score
  (`pointsAwayPlayer`, `pointsAwayOpp` on `POST /api/eval/move`) only in 5-
  and 7-point matches, so it uses the same ranking.
- Cube decisions (implemented) are evaluated with the correct side on roll.
  The net scores after-states, so a double is evaluated from the opponent's
  after-state, inverted. A take/pass response is evaluated from the
  responder's own after-state. A player without cube access is never advised
  to double.

### Cube equity (cube efficiency)

Cube values are cubeful match winning chances approximated with Janowski's
cube efficiency (`CubefulEquityCalculator`, implemented). The Mars bot and
the analysis use the same values.

`cubeful = (1 − x) × dead + x × live`, with `x = 0.68`:

- **dead:** the cubeless match equity of the outcome probabilities (gammons
  and backgammons included) at the cube value of the position.
- **live:** the match equity with a fully live cube, from the cubeless win
  probability `p` only.
  - A player cashes as soon as `p` reaches the opponent's take point. So the
    live equity runs linearly between the opponent's cash point (losing the
    cube value) and the player's cash point (winning the cube value), and is
    flat outside them.
  - An owned cube can only be cashed by its owner. With the player owning the
    cube, the line starts at `p = 0`. With the opponent owning it, the line
    ends at `p = 1`.
- **Take point:** `(pass − lose doubled) / (win doubled − lose doubled)` from
  the match equity table at the doubled cube (dead cube, without gammons).

| Value | Cube | Ownership after the action |
| --- | --- | --- |
| No double | current | unchanged (centred or player) |
| Double/take | doubled | opponent |
| Double/pass | — | exact: player wins the current cube value |
| Take | doubled | player |
| Pass | — | exact: player loses the current cube value |

A double therefore also pays for the cube ownership it hands to the opponent.
Without it, a cubeless model doubles whenever the player is slightly ahead.
At 1-away/1-away the live equity equals the win probability, so the cube
changes nothing.

### Decisions

- **Checker decision:** a roll with at least two distinct resulting
  positions. Forced moves (zero or one distinct resulting position) are not
  decisions.
- **Cube decision** (5/7-point Backgammon only):
  - every pre-roll position where the player may double (the cube is
    centred or owned by the player, and no offer is pending);
  - every take/pass response to a double.

A correct no-double outside the configured close-decision threshold is
evaluated but excluded from decision counts and error rates.

### Decision classes

Thresholds are in EMG (cash games: money equity). They are configurable per
game modus; every modus starts with the same values.

| Class | Rule |
| --- | --- |
| Brilliant | the played move is the best move, at least 0.08 better than the second-best, and not the first choice at 1-ply (needs the 2-ply reference) |
| Best | the played move is the best move |
| Good | loss < 0.02 |
| Error | 0.02 ≤ loss < 0.08 |
| Blunder | loss ≥ 0.08 |

Cube decisions use the same classes. A cube decision's loss is the
difference between the best and the played action among no double,
double/take and double/pass (or take and pass). These are cube-efficiency
approximations of cubeful values; see [Cube equity](#cube-equity-cube-efficiency).

### Reference strength

- Default: 1-ply evaluation of every candidate. 2-ply can be configured
  (`ANALYSIS__SEARCH_DEPTH=TwoPly`), but misses the latency target; see
  [Performance](#performance).
- Brilliant needs the 2-ply reference, so the 1-ply default grades no move as
  Brilliant.
- Luck is always evaluated at 1-ply.

### Error rate

`error rate = 1000 × Σ equity loss / number of decisions`, in milli-EMG (cash
games: milli money equity). It counts checker and cube decisions together. The
checker and cube error rates are also reported separately
([error rate](https://bkgm.com/gloss/lookup.cgi?pat=error+rate)).

### Luck

- **Luck of a turn:** the equity after the best play of the actual roll,
  minus the probability-weighted mean of that value over all 21 rolls
  (doubles 1/36, other rolls 2/36). Values are evaluated at 1-ply from the
  rolling player's perspective. A roll without a legal move uses the
  unchanged position.
- **Net luck** of a player: their luck sum minus the opponent's luck sum, in
  MWC. Cash games convert money equity to the same scale with `netLuck / 2`.
- **Luck factor:** `clamp(50 + 100 × netLuck, 0, 100)` %.
  - 50 % means neutral dice.
  - 100 % means the dice alone carried the player from 50 % to a win
    (net luck +0.5 MWC).
  - This mapping is a GammonX definition; the
    [luck factor](https://www.bkgm.com/gloss/lookup.cgi?luck+factor) glossary
    entry gives no percentage scale.

### Analysis version

Every analysis result carries a version string. It is made of the net name per
game modus (from `training_net.dat.meta.json`), the reference ply, the
thresholds version and the result format. Example: `Backgammon:td070.gen13-4-run3/2ply/t1/v4`.
The `v4` suffix separates results from cached entries without scores.

- Cached results are keyed by match and version.
- Persisted summaries store the version.

## Statistics

Shown per player for a game and for a match.

- Rating change (Ranked only, after the match)
- Error rate (total, checker, cube)
- Luck factor
- **Decision stats:** Brilliant, Best, Good, Error, Blunder, total decisions,
  equity loss, MWC loss
  ([MWC](https://www.bkgm.com/gloss/lookup.cgi?match+winning+chances)), EMG
  (not for cash games)
- **Cube stats** (Backgammon 5/7-point matches only): Best, Good, Error,
  Blunder, decisions

### Statistics by period (proposal)

Regular and analysis statistics use the same period selection.

- **Last N days** includes today so far and the preceding N − 1 UTC calendar
  days. The 7-day and 30-day presets follow this rule. For example, on
  15 December 2026 UTC, the last 7 days cover 9–15 December inclusive.
- **Custom date range** includes both the start and end dates in UTC.
- **All time** reads the existing all-time totals directly.

Each match belongs to the UTC date it ended, even if analysis finishes
later. For a date range, combine the daily totals before calculating rates
and averages. Days without matches contribute nothing.

| Field | Meaning in one player's variant, type and modus |
| --- | --- |
| `AnalysedMatches` | Number of distinct matches in the period with a complete, accepted summary for this player. `MatchesPlayed` counts all completed matches in the period. |
| `Decisions` | Sum of `Checker.Total` and `Cube.Total` across accepted summaries. Keep the two subtotals and their class counts separately. |
| Class counts | Each counted decision contributes to exactly one of Brilliant, Best, Good, Error or Blunder. Forced moves and uncounted cube positions contribute nothing. |
| `ErrorRate` | 1,000 times total equity loss divided by total counted decisions. Use the corresponding losses and counts for `CheckerErrorRate` and `CubeErrorRate`. |
| `AvgLuckFactor` | Arithmetic mean of the match luck factors, weighting each analysed match equally. |
| `AvgEmgLoss` | Mean total EMG loss per analysed match, including checker and cube losses. |

For example, 10 decisions at rate 20 and 90 at rate 5 give an overall
rate of 6.5. Store unrounded loss totals and counts so rounding individual
rates cannot change the result. A supported rate with zero decisions is
zero. Cash uses money equity for checker decisions and omits EMG and cube
statistics. Matches without a summary, including older matches, contribute
no samples to any analysis average. A later backfill can count them once.

## Architecture

| Responsibility | Project |
| --- | --- |
| Replay a MAT history into decision records | `GammonX.Engine` |
| Evaluate candidates, grade decisions, luck, game summaries; endpoint `POST /api/analysis/game` with its own concurrency limit | `GammonX.Mars.NN`, `GammonX.Mars.Server` |
| On-demand `AnalysisController` and the analysis cache (implemented); the after-game worker | `GammonX.Server` |
| Analysis cache items for the DISTRIBUTED cache type (`POST /analysis/{get\|put\|claim\|release}`, implemented) | `GammonX.Lambda`, `GammonX.DynamoDb`; see [dynamodb-cache-table.md](dynamodb-cache-table.md) |
| Persist summaries and aggregate them into `PlayerStats` (planned) | `GammonX.Lambda`, `GammonX.DynamoDb` |
| Read storage: match listing (`GET /players/{id}/matches`, read by the app client directly), match history (`GET /matches/{id}/history`, game service only), rating change per match (implemented) | `GammonX.Lambda`, `GammonX.DynamoDb`; see [dynamodb-storage-table.md](dynamodb-storage-table.md) |
| Shared contracts | `GammonX.Models` |

- Live and stored analyses share one path: at game end, the in-memory game
  history is serialized to MAT and analysed like a stored history.
- **Replay** (`GammonX.Engine.Analysis.MatchReplayService`, implemented):
  - It replays a parsed MAT history from the initial position and records
    every roll as a `CheckerDecisionRecord`, including forced rolls, which
    luck needs.
  - It records every cube action, and every pre-roll position with cube
    access, as a `CubeDecisionRecord`. The analysis decides which records
    count as decisions.
  - The match score before each game comes from the preceding games and the
    match length supplied by the caller (`null` for cash games). The match MAT
    stores the number of games, not the match length.
  - A history that cannot have been played (an illegal move, unused dice, a
    cube action without access) is rejected with `InvalidDataException`.
- The game server calls Mars. In the planned persistence flow, the server
  sends completed summaries to Lambda through `ANALYSIS_COMPLETED`. The
  handler only needs the message and the affected DynamoDB items.
- Mars shares its host with the live bot. Analyses run under a separate,
  configurable concurrency limit (start: one game at a time), so bot moves
  keep priority.
- Latency target: 2–4 s per analysed game.

## Analysis endpoint (Mars)

`POST /api/analysis/game` on the Mars server analyses one game (implemented).

Request (`AnalyzeGameRequestContract`):

```json
{
  "history": "<base64 of the GZip-compressed MAT text of one game>",
  "format": 0,
  "matchLength": 7,
  "whitePoints": 2,
  "blackPoints": 4
}
```

- `history` uses the binary encoding of the stored history items
  (`MATParser.EncodeBinary`, see
  [dynamodb-storage-table.md](dynamodb-storage-table.md)). A stored game
  history is passed on without decoding. The recorded test games (3.5–5.7 KB
  of MAT text) take 1.0–1.3 KB as base64.
- `format` is `MAT` (0).
- `matchLength` is `null` for cash games. `whitePoints` and `blackPoints`
  are the score before the game.

Response: `ResponseContract<GameAnalysisPayload>` with:

- `gameId`, `modus`, `version`;
- `white` and `black`: `PlayerAnalysisSummaryContract`;
- Each player summary includes `points` awarded to that player.
- `decisions` in chronological order. Each decision has `kind`, `turnIndex`,
  `isWhite`, `counted`, `class`, `loss` and `mwcLoss`.
  - Checker decisions add `dice`, `luck` and `candidates`, where each
    candidate has `moves`, `value`, `loss` and `played`. When the evaluator
    supplies outcome probabilities, `gameWinProbability` is the moving player's
    chance of winning this game (0 to 1), including gammons and backgammons.
    The opponent's chance is its complement. In point matches `value` is the
    chance of winning the match. Cash `value` is money equity.
  - Cube decisions add `action`, `bestAction` and the `cube` equities.
  - Only counted checker errors and blunders include `boardBefore`, the
    non-inverted `BoardModelContract` immediately before the first move of the
    roll. The candidate marked `played` then uses the recorded step order.
    Draw each alternative from the same position. A smaller `loss` than the
    played candidate's indicates a better line.

`POST /api/analysis/match` analyses all games or a selected set of games from a match.

- Request (`AnalyzeMatchRequestContract`): `history` holds the base64 GZip MAT
  of the whole match, the binary encoding of the stored match history item,
  plus `format` and `matchLength` (`null` for cash games). Optional `gameIds`
  selects which games to replay and analyse. Omit it to analyse the entire match.
- The score before each selected game is derived from all preceding games.
- Response (`MatchAnalysisPayload`):
  - `matchId`;
  - `white` and `black`: the player summaries combined over the returned games;
  - `games`: one `GameAnalysisPayload` per selected game, in the order played.
- Each game takes its own analysis slot. A single-game request, such as the
  quick analysis after a game, can therefore run between the games of a
  match analysis. If no slot becomes free for one of the games, the whole
  request answers 503.

| Status | Code | When |
| --- | --- | --- |
| 200 | `OK` | analysed |
| 400 | `INVALID_HISTORY` | the history cannot be decoded or replayed, or `gameIds` is empty or contains a game outside the match |
| 503 | `ANALYSIS_BUSY` | no analysis slot became free within the queue timeout; `Retry-After` gives the timeout in seconds |

Configuration (section `ANALYSIS`, environment variables `ANALYSIS__*`;
defaults in `AnalysisServiceOptions`, listed in the Mars `.env` template):

| Variable | Default | Meaning |
| --- | --- | --- |
| `ANALYSIS__MAX_CONCURRENT_GAMES` | `1` | games analysed at the same time |
| `ANALYSIS__MAX_DEGREE_OF_PARALLELISM` | `2` | decisions of one game analysed in parallel |
| `ANALYSIS__SEARCH_DEPTH` | `OnePly` | reference depth, `OnePly` or `TwoPly` |
| `ANALYSIS__QUEUE_TIMEOUT_SECONDS` | `30` | wait for a free slot before answering 503 |
| `ANALYSIS__TOP_CANDIDATE_COUNT` | `5` | best candidates returned per checker decision |

Only the analysis endpoints take an analysis slot. The bot endpoints
(`/api/eval/*`) are never limited, so live bot moves keep priority.

`GET /api/analysis/version` returns the analysis version the server grades
with (`AnalysisVersionPayload.version`, implemented): the
[analysis versions](#analysis-version) of all game modi, ordered by game modus
and joined with `;`. The game server keys cached analyses with it.

### Performance

Measured on 2026-12-12 with `nn analysis` in `GammonX.Server.Performance`:
- Release build, ONNX Runtime with one intra-op thread, dev laptop pinned to
  CPUs 2–9 (`GAMMONX_PERF_AFFINITY=3FC`);
- one seeded 1-ply self-play game per modus, analysed at a 7-point match
  score, luck included;
- 2 decisions in parallel.

| Modus | Turns | 1-ply wall / CPU | 2-ply wall / CPU | Base64 history |
| --- | --- | --- | --- | --- |
| Backgammon | 61 | 0.39 s / 0.48 s | 4.1 s / 5.5 s | 1,052 B |
| Tavla | 61 | 0.32 s / 0.38 s | 3.8 s / 5.1 s | 1,044 B |
| Portes | 61 | 0.33 s / 0.36 s | 4.2 s / 5.8 s | 1,044 B |
| Plakoto | 106 | 0.80 s / 0.86 s | 13.9 s / 17.6 s | 1,376 B |
| Fevga | 97 | 0.98 s / 1.23 s | 15.7 s / 20.7 s | 1,360 B |

- 1-ply stays within the 2–4 s target; 2-ply misses it for every modus.
- With 3 decisions in parallel, 2-ply is only 10–15 % faster (Backgammon
  3.6 s, Fevga 13.8 s). All forward passes go through one inference worker,
  so CPU time is only about 1.3× the wall time.
- Self-play games are shorter than many human games. The production host
  (2–3 burst vCPUs) is slower than the pinned dev cores.

Whole matches (`nn analysis-match`, same setup, 7-point matches):
- one seeded 1-ply self-play match per variant, without doubling cube;
- analysed game by game like `POST /api/analysis/match`.

| Variant | Games | Turns | 1-ply wall / CPU | 2-ply wall / CPU | Base64 history |
| --- | --- | --- | --- | --- | --- |
| Backgammon | 12 | 698 | 4.1 s / 5.4 s | 45.2 s / 55.5 s | 7,296 B |
| Tavla | 12 | 698 | 3.3 s / 4.0 s | 44.7 s / 50.7 s | 7,296 B |
| Tavli (Portes, Plakoto, Fevga) | 5 | 393 | 2.6 s / 3.1 s | 45.6 s / 54.5 s | 4,520 B |

- At 1-ply a whole 7-point match takes 3–4 s, about 0.3–0.5 s per game.
- At 2-ply it takes about 45 s, so 2-ply match analysis only fits a background
  job (iteration 3), not an on-demand request.
- The self-play matches have no doubling cube and mostly single-point games,
  so they are longer than typical cube matches.
- Backgammon and Tavla played the same games: same seeds, the same starting
  position, and the same net (`td070.gen13-4-run3`) for both modi.

### Match scores

A resignation between rounds can award points without a new game. MAT
records the difference between each final session score and the points won
in games in a `White Match Award` or `Black Match Award` header when
nonzero. The game server and storage add these awards to the match totals.
Individual game scores, pre-game scores and Mars selections include only
points from games.

A resignation or turn timeout with legal moves remaining marks the game
with `;[Interrupted Turn 'true']` in MAT. Replay validates the final moves
as a proper prefix of a legal turn, preserves the resulting board and
excludes that unfinished checker decision. Completed turns still require
a legal final position.

## Analysis API (game server)

The game server serves analysis to the two players of a match. They can open
a match from the storage API's match list (`GET /players/{id}/matches`) or poll
the link from a game-end or match-end event.

| Route | Answer |
| --- | --- |
| `GET api/analysis/matches/{matchId}?playerId=` | `MatchAnalysisViewPayload`: both players' summaries, their rating changes (Ranked only, `null` until the rating is calculated) and the summaries of every game, without decisions |
| `GET api/analysis/matches/{matchId}/summary?playerId=` | `MatchAnalysisViewPayload` from the match-end event view while it is cached, with `null` rating changes; afterwards the stored match as above |
| `GET api/analysis/matches/{matchId}/games/{gameId}?playerId=` | `GameAnalysisPayload` with both summaries and only the caller's decisions, including `boardBefore` for their checker errors and blunders |
| `GET api/analysis/matches/{matchId}/games/{gameId}/summary?playerId=` | `GameAnalysisPayload` with both players' aggregates and an empty `decisions` array, available after the game in all modes |

- `playerId` names the caller. It must match the signed-in player (the
  development policy accepts anonymous callers), and the player must have
  played the match.
- The game server presents `boardBefore` and every candidate's `moves` in
  the caller's live board orientation. Both players see their own checkers
  as white. Clients draw the returned coordinates directly, including for
  moves without a snapshot. The `white` and `black` summaries and decision
  `isWhite` still identify the recorded seats. The server applies this
  conversion when building the response, leaving the cached Mars result
  in its original orientation.
- **Stored match flow:**
  1. the game server reads the stored history and the match context
     (`GET /matches/{id}/history`), and checks the players before anything
     else;
  2. it reads the [analysis version](#analysis-version) of the analysis
     service, kept for 5 minutes;
  3. it returns the cached analysis of that match and version;
  4. on a match-cache miss, it starts a background run and answers `202`.
     The run reuses game analyses for that version, including results from
     jobs already queued or running on this server. It asks
     `POST /api/analysis/match` to analyse games still missing. It caches each
     recovered game individually, then combines the checker, cube and luck totals from every game in round order and
     caches the completed match. Further requests for the match join that run.
- Live and stored analyses use [game claims](dynamodb-cache-table.md#game-analysis-claims)
  to share in-flight work across servers. Deploy the cache Lambda with
  `claim` and `release` before updating DISTRIBUTED game servers.
- When deploying the services separately, deploy Mars with `gameIds` support
  before deploying the game server that sends game selections.
- The analysis service is reached through `IMatchAnalysisClient`;
  `MarsAnalysisClient` implements it with the Mars endpoints above. Another
  neural net service can replace it if it returns `GameAnalysisPayload` and
  `MatchAnalysisPayload` and changes its version whenever its grading changes.
- A finished run keeps answering for one minute, so both players are served
  even if the analysis could not be cached. A failed run is reported to one
  request; the next request starts a new run.
- **Cache:** a completed match or individual game has its own entry per
  analysis version. The entry holds both players' analyses, and visibility
  is applied to each response. Entries are kept for 24 hours:
  - `LOCAL`: in process memory, at most 100 entries in total;
  - `DISTRIBUTED`: in the cache table through `POST /analysis/{get|put|claim|release}`, as
    GZip JSON. An analysis above 350 KB compressed is not cached.

| Status | Code | When |
| --- | --- | --- |
| 200 | `OK` | the analysis is ready |
| 202 | `ANALYSIS_PENDING` | analysis is queued or running, or a `waitForHistory=true` request is waiting for match history; `Retry-After: 2` |
| 403 | | the caller is not the signed-in player or did not play the match |
| 404 | `NO_HISTORY` | no history is stored for the match |
| 404 | `GAME_NOT_FOUND` | the requested game is missing or unfinished |
| 422 | `INVALID_HISTORY` | Mars cannot replay the history |
| 503 | `ANALYSIS_UNAVAILABLE` | the game analysis queue is full, or the storage API or Mars failed, is busy or timed out; `Retry-After` gives the wait in seconds |

Configuration (section `BOT_SERVICE`):

| Variable | Default | Meaning |
| --- | --- | --- |
| `BOT_SERVICE__ANALYSIS_TIMEOUT_SECONDS` | `120` | timeout of one Mars game or match analysis request, separate from the bot move timeout `BOT_SERVICE__TIMEOUT_SECONDS` |
| `REPOSITORY__REGION` | none | signs the storage requests with SigV4; required where API Gateway authorizes `GET /matches/{id}/history` with `AWS_IAM` |

### After a game or match ends

Resolve `analysisUrl` from the [SignalR end event](matchmaking-lobby.md#analysis-links-after-play)
against the game service base URL, with its configured path prefix and a
trailing slash. The URL identifies the recipient with `playerId`. Poll it
using `Retry-After` while the response is `202`, and allow a bounded retry
window for an unavailable service or delayed history publication.

- **After a game:** the game server snapshots its MAT history, match length
  and pre-game scores and offers the job to a background worker, including
  for the final game when the match ends. Each server instance processes one
  game at a time with up to 32 queued jobs. Up to 32 more jobs can wait
  asynchronously for space outside the match lease. Further offers are
  rejected and logged. The worker writes the result to the cache, which
  other instances share in `DISTRIBUTED` mode. If a job is rejected or fails,
  a poll can queue it from the active match. Pending polls skip MAT
  formatting. Once the session is retired, a cache miss uses the stored
  match path and returns just the requested game's aggregates.
- **After a match:** the server captures the players, final scores, match
  context and ordered round results before retiring the session. After the
  final game job, the worker reads the versioned games in parallel and
  checks each result against the snapshot. It caches the decision-free
  match view for five minutes. The event link points at the match
  `/summary` route, which returns this view before storage publication.
  A poll on the producing server returns `202` while the job is pending.
  Another server can serve the completed view from the distributed cache.
  The event view contains the grading version at completion and null
  rating changes. Ranked players can poll [ratingUrl](dynamodb-storage-table.md#rating-change-url)
  independently or open the match route, which never serves the event view.
- **`waitForHistory=true`** only makes a route wait: while the players or
  the history of a just-ended match are not yet stored, it answers `202`
  with `Retry-After` instead of `403` or `404 NO_HISTORY`. Full analysis
  opened from the match-end screen sends it on the match route and the
  individual game route (without `/summary`, to receive the caller's
  decisions). Keep the same query when polling. Requests from the history
  list omit it, so a match without history answers `404` instead of
  polling forever.
- If a game is unavailable or the event view has expired, the link uses
  the stored match flow. Early polls can return `202` while the match and
  its players are being published. This recovery requires a configured
  history repository. The simple repository returns `503` on a miss.
  End events without a concluded game omit `analysisUrl`.

The `GammonX.Server` meter reports `gammonx.server.analysis.queue.wait`
in milliseconds from first offer to processing, plus game counts under
`gammonx.server.analysis.deferred`, `gammonx.server.analysis.rejected`
and `gammonx.server.analysis.missing` (games requested during match recovery).

## Known limitations

These are accepted gaps of the current scope (future work):

- **Cube equity is an approximation:**
  - the cube efficiency is a constant (0.68), not a value per position type
    (for example higher in races);
  - the live part ignores gammons;
  - take points ignore the value of a recube.
  A full cubeful evaluation (for example a cube-aware search) would be more
  accurate.
- **Tavla and Tavli use the Kazaross-XG2 match equity table.** It assumes
  Backgammon cube play, which these variants don't have; a cubeless table per
  game modus would be more accurate.
- **No Crawford rule:** neither the game nor the match equity table
  distinguishes the Crawford game.
- **Bot cube in cash games:** the Mars bot evaluates cash-game cube decisions
  as a 1-point match. Cash games have no cube stats.
- **Selective 2-ply** (2-ply only for the best 1-ply candidates) is not
  supported.
- **Running analyses are tracked per game server instance:** two instances
  can analyse the same match at the same time; the shared cache keeps this
  rare.

## Blunder library (proposal)

Players can revisit their own counted checker and cube blunders or practise
them as training cards. Each entry contains the position before the decision,
the rules and score, the player's perspective, the dice or cube offer, and
the original versioned analysis. The saved answer includes the played and
best choices, alternatives, equities, loss and grade.

The position and answer must work after the match history and caches have
expired. Showing the original answer requires no Mars call. Recomputing the
position can show a newer evaluation alongside the original. A practice
prompt hides the answer until the player responds. Only the owner can list
or open entries, even if the opponent can view the match summary.
