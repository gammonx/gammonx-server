# Changelog

## 27.12.2026
- promoted the Mars default net to gen14-5 run 1 for Backgammon, Tavla and Portes

## 08.12.2026 (2)
- engine move generation no longer allocates per search step: identical results, a 2-ply evaluation allocates 57 MB instead of 353 MB and is 16–33 % faster on a fast core
	- unique move generation deduplicates positions with flat integer keys in a reusable `PositionIndex` instead of board copies
	- searches apply and undo moves without history events; Mars 2-ply replies use the same history-free step
	- precomputed `BoardGeometry` and a read-once `BoardView` in the engine replace the `IBoardModel` operator delegates (`MoveOperator`, `RecoverRollOperator`, `CanBearOffOperator`, `IsInHomeOperator`, `IsInStartOperator`) and the Mars `FeatureView`/`FeatureGeometry`
	- `ExploreLegalMoveSequences` takes a struct visitor (`IMoveSequenceVisitor`) instead of a callback delegate
	- board equality and hash codes use one flat position key
	- the public `MoveCheckerTo` writes two history objects per move instead of eight
	- removed the `GenerationClone` and `TraversalSnapshot` evaluation metric stages
	- performance harness: `nn movegen-parity` checks move generation results against a recorded reference; `nn profile` samples allocations by type

## 08.12.2026
- mars 2-ply search keeps a single evaluation path: sequential candidates, batches filled across rolls, one reused working board and per-search feature buffers (unchanged default behavior)
	- removed the opt-in switches `ParallelCandidateCount`, `BatchAcrossRolls`, `ReuseReplyBoard` and `ReuseFeatureBuffers` and the clone-per-reply search
	- 1-ply evaluations (Easy, Medium, Hard) predict their candidates in batches of up to 32 rows instead of one forward pass per candidate
	- 2-ply evaluations score each distinct opponent reply position of a root candidate once: 7–11 % fewer rows, identical results, about 4–6 % less CPU
	- the feature model reads each board once and uses precomputed movement geometry per game modus instead of the board operators per point: the feature stage takes about half the time and no longer allocates; 2-ply evaluations are about 14–16 % faster on a fast core with bit-identical feature values
	- performance harness: `nn feature-parity` checks feature values bit by bit against a recorded reference
	- performance harness: `nn cold-start-requests`, and `nn input-reuse` reports duplicates across root candidates, pass rows and skipped repeats
	- performance harness: `nn eval --iterations N` and `GAMMONX_PERF_LEVEL` for `nn cpu-case`
	- performance harness: `nn forward-sweep`, `GAMMONX_PERF_AFFINITY` (processor pinning) and a Hard probe in `nn inference`; recorded the evaluation batching study, the inference batch size stays at 32 rows
	- removed the `nn candidate-windows`, `nn roll-batching` and `nn window-case` benchmarks and the `gammonx.evaluation.candidates.active`, `gammonx.evaluation.replies.retained` and `gammonx.evaluation.features.retained` metrics
- mars server runs inference via ONNX Runtime instead of TorchSharp
	- embeds the converted `training_net.onnx` models; the `.dat` models stay in the repository as conversion source
	- `.dat` to `.onnx` converter in `scripts/mars-onnx-export` with parity fixtures and a model promotion workflow
	- split `GammonX.Mars.NN` into the runtime-independent base library, `GammonX.Mars.NN.TorchSharp` (training) and `GammonX.Mars.NN.Onnx` (server)
	- `OMP_NUM_THREADS`/`MKL_NUM_THREADS` keep setting the intra-op threads; `TORCH_INTEROP_THREADS` is no longer read (sequential execution)
	- mars image shrinks from 1.0 GB to 0.42 GB; 2-ply evaluations are about 4–5 % faster and a process needs about 115 MB less private memory
	- performance harness supports `nn ... --backend torchsharp|onnx` and `nn compare-backends`; recorded a TorchSharp/ONNX Runtime baseline
- removed unused packages
- performance harness: `nn input-reuse` reports duplicate feature rows across 2-ply root candidates and the cost of an exact-key lookup; an inference cache across root candidates is not pursued (6 of 104,291 rows repeat)

## 05.12.2026 (2)
- fixed `force-disconnect` on hub connect: cancelling a paired queue ID is rejected again with `QUEUE_ERROR` and keeps the match lobby; only cancelling the match ID abandons an unstarted lobby

## 05.12.2026
- game service stateless support
	- add support for `CACHE_TYPE` `LOCAL` and `DISTRIBUTED`
	- lambda `AWS__CACHE_TYPE` defaults to `LOCAL`: ignores the cache table and disables the `lobby`/`session` routes
	- lambda creates tables only against local DynamoDB endpoints, never in AWS
	- park the distributed polling workers after `WORKER_IDLE_TIMEOUT_SECONDS` without activity
	- performance harness supports `--cache-type local|distributed`; recorded a LOCAL/DISTRIBUTED baseline
	- a pairing rejected by Lambda no longer aborts the distributed matchmaking pass of the remaining queues
	- distributed lobby cleanup passes use `CACHE_TIMEOUT_SECONDS` as time budget instead of 1 second
- fixed client compatibility of `bot` matchmaking: `join` returns the queue ID again; the first poll returns the match ID
- `ranked` matchmaking waits a 5 second grace period for a human opponent before falling back to a bot

## 24.11.2026
- fixed `normal` matchmaking regression
- cancellation support for match lobby cleanup worker
- publish match lobby before removing queue entries

## 24.11.2026
- Load Test findings
	- reduce unused board/history allocations on hot paths
	- omit move sequences and dice rolls for waiting player
	- set loglevel to `Error` for prod deployments
	- made match cleanup more robust
	- minor improvements in matchmaking
	- made turn timer more robust. Invented concept of obligated turn actions
	- made bot turn recovery more robust. Added bot turn recovery hosted service
	- more improvements on memory allocation and GC pressure
	- send direct single and combined move hints by default using the existing game-state contract

## 15.11.2026
- ranked matchmaking
	- allow a matching bot as playing opponent if no human is found
- signalR hub improvements
	- made match session repo thread safe (lock leases)
	- made connect/disconnect handling more robust
	- reset double cube on game resignation
	- clean up match lobbies
	- improvements to disconnect timers
	- align points awarded on resign game with official rules

## 14.11.2026
- mars neural net changes
	- update net architecture of Fevga and Plakoto
	- give Fevga and Plakoto a three-head output
- mars training
	- allow multiple input training csv
	- allow concurrent training on same csv
- added AGENTS.md
- return rating gain/loss url after ranked
- fixed some gaps in the rating and rating period calculation
	- concurrent updates of winner/loser snapshots
	- match strength calculation
	- consider rating period inactivity 

## 11.11.2026
- mars neural net changes
	- turn input is properly passed
	- introduced trailing count for feature vector holding 4+ checkers
	- fixed home board gammon/backgammon evaluation
	- record one prediction per move: two-ply when searched, otherwise one-ply; use it for TD bootstrapping
	- fixed feature vector normalization
	- released mars default net gen13 final candidate

## 03.11.2026
### Fixes
- Mars Bot
	- set TorchSharp `OMP_NUM_THREADS` and `MKL_NUM_THREADS` env variables to 1
	- default Mars requests to one attempt so timed-out evaluations are not automatically retried before the Expert-to-Hard fallback
	- propagate Mars request cancellation through move generation, search and inference while preserving board restoration and feature-buffer ownership

## 29.10.2026
### Fixes
- made JoinRequest validation for bot queue more robust
- made turn timer match mode specific
- made match and game session cloneable through out the stack
- made pre-error match and game states retrievable
- performance enhancements
	- significantly reduced memory allocation and GC pressure
	- reduced 2-ply latency by about 40%-50%

## 17.09.2026
- added general implementation for a `ResilientHttpClient`
- added general implementation for a `ResilientExecutor`
- mars bot enhancements
	- implemented resiliency patterns (retry/timeouts/cancellation)
	- added mars specific health check
	- added temporarily fallback if `BotLevel.Expert` calculation exceeds request timeout
	- added env variables `BOT_SERVICE__MAX_RETRY_ATTEMPTS` and `BOT_SERVICE__RETRY_BASE_DELAY_MILLISECONDS`

## 16.09.2026
- accept `BotLevel` from `JoinRequest`

## 15.09.2026
### Fixes
- increase race tolerance for lambda handlers

## 15.09.2026
### Fixes
- made lambda sqs handler aware of `EVENT_TYPE` message attribute

## 15.09.2026
### Fixes
- fixed match history on disconnects
- made work enqueuing more robust
- fixed undo move after checker hit
- reviewed disconnect + cleanup handling

## 15.09.2026
### Fixes
- made stats fifo queue config aware and optional

## 12.09.2026
### Breaking changes
- `PlayerGamesResponseContract.Games[].Duration` (`TimeSpan`) to (`long`) Milliseconds
- `EventDisconnectedPayload` (`TimeSpan`) to (`long`) Milliseconds
- match/game history is now persisted as strict binary MAT data in DynamoDB
- canonical persistence formats for UUIDs, timestamps, durations, and numbers
- game completion, match completion, and rating SQS messages now contain both player records in one composite work contract
- player rating lookup route changed to `GET /players/{id}/rating/{variant}/{type}`

### Fixes
- hardened player statistics for consecutive matches, unfinished data, and invalid or missing values
- fixed player-scoped match lookup during statistics updates
- remediation of db layer
	- implemented dynamo db query pagination.
	- batched recursive deletion with retry handling.
	- transactional put API with conditions.
	- per-match Glicko-2 calculation without historical replay.
	- atomically persists both player detail records with one shared game or match history.
	- atomically persists both player ratings and rating periods; duplicate match delivery no longer increments ratings twice.
	- ranked matchmaking now reads ratings for the requested match type instead of always using seven-point ratings.
	- protects concurrent rating updates with strongly consistent reads, optimistic revisions, and bounded recalculation retries.
	- orders stats work per player through an SQS FIFO queue and deduplicates messages by match and player.
	- requires persisted source matches and prevents stale stats messages from overwriting newer aggregates.
	- reports failed SQS records individually so successful records in the same Lambda batch are not retried.
	- retries transient SQS publish failures and propagates permanent or partial batch failures to the caller.
	- fails fast when real queue mode is enabled with incomplete typed queue configuration.
	- exposes work queue reachability through the existing server health endpoint.

## 10.09.2026
- updated default nn model to gen11
- proper equality and hashcode implementation for base board models
- some general cleanup regarding test environment, setup and others

## 08.09.2026
### Mars Bot
- updated default nn model to gen10
- made eval call chain async
- enabled CUDA device mode for bot eval and training pipeline
- completely refactored the training pipeline (see gammonx-training repo for details)
	- output constraints for default model
	- implemented 2-ply search
	- some performance optimizations for hand crafted model features
	- introduced model metadata
	- increased net architecture for default models
	- implemented monotonic cumulative output mode for default models
	- removed cheap and race feature eval, always run full eval
	- memory optimizations for feature extractors
	- fixed forward TD view calculator
- training console modes
	- added rank aware exploration and its analysis
	- added selective 2-ply search and its analysis
	- allow a per game group shuffle
	- added different sidecars to recalculate existing training data
	- made use of a binary file format for reading and processing training data
### Engine
- refactored legal move generation for bot purposes returning a list of move which results in unique end board state (`GetUniqueLegalMoveSequences`)
- reduced memory load/object assignments for board base model implementation. Assigning static instances for hot paths (`RecoverRollOperator`/`IsInHomeOperator `)
- fixed property getters of board implementations
- added "TwoPly" as new bot level 

## 18.08.2026

### NEW
- cube actions as history events

### FIXES
- fixed cube eval when using nn model
- fixed some recover roll quirks in the implementation
- some fixes in cube eval on edge cases (e.g. re-double)
- fixed backgammon board contract deserialization

## 14.06.2026

### NEW
- upgraded all projects to net10
- unified package reference management into build props
- upgraded game service and lambda container image to net10

### FIXES
- patched some package references with known vulnerabilities

## 13.06.2026

### NEW
- Mars Bot
	- Neural Nets for Backgammon, Tavla, Portes (gen2)
	- Replacing the wildbg implementation, deprecate wildbg
	- gen9 plakoto/fevga bot
	- introduce cube eval to mars bot
- Bot levels (easy, normal, hard)

### FIXES
- error in match/game processing does not block match flow
- properly display cube state at the start of a game/match

## 28.05.2026

### NEW
- Mars Bot Project
	- minor refactorings towards extensibility for future game modus support
	- added additional library for centralizing TorchSharp access
	- made mars server ready for neural net usage
	- added console app for training data generation and model training
	- neural net for plakoto (gen6)
	- neural net for fevga (gen6)

### FIXES
- replaced alpine with debian based image for mars service
- fixed cross match session timer expiry which leads to unwanted force-disconnect event


## 17.05.2026

### NEW
- AWS Cognito integration
### FIXES
- fixed lambda event type mapping and api routing
- fixed game server docker image


## 17.04.2026

### NEW
- Mars Bot Project ALPHA
	- Fevga bot implementation based on features and 1ply lookahead
	- Plakoto bot implementation based on features and 1ply lookahead
	- new container service
### FIXES
- fixed an issue where on undo move pinned checkers where not reset properly
- encapsulated game history management into engine


## 02.04.2026

### NEW
- `double-accepted` event with game state if a double offer is accepted
- matchmaking queue entry ttl if no touch from poll (30s)
- REST Controller and SignalR accepts jwt bearer token
	- processes claims `playerId` + `matchId`
    - required for disconnect handling
    - no "real" token validation in place
- onConnected behavior
	- sends `player-connected` with `EventMatchLobbyPayload` contains allowed command `JoinMatch`
	- connect cases:
	    - case GameLive > `GameState` command
		- case NoActiveGame > `MatchState` command
		- case NoMatch > `JoinMatch` command
- onDisconnected behavior
	- sends `player-disconnected` with `EventDisconnectedPayload` (contains grace period + expiration)
	- single grace period per match and per player
	- grace period exceeded > resignMatch
    - [See disconnect handling](docs/poc/disconnect.md)
- turn timers for players
    - new event `turn-timer` with `EventTurnTimerPayload`
    - `EventTurnTimerPayload` contains expiration date until the next expected command must be called
	- affects both players simultaneously on certain situations (e.g. when JoinMatch, StartMatch, StartGame is expected from both)
    - event is sent halfway through the full timeout. Full timeout 60s, event sent at 30s
    - if expiration date is exceeded the game/match is resigned
- the matches controller offers new endpoint `queues/{queueId}/cancel`
	- removes the queue entry from the matchmaking service
	- allows to cancel and directly re-enter a match search
	- same payload as poll request `queues/{queueId}`
### FIXES
- improved game flow. On socket connected event, client receives allowed command to join the match
- fixed an issue where `StartMatch` event is not sent if bot wins opening roll
	- https://github.com/gammonx/gammonx-server/issues/22
- fixed an issue where `game-waiting` event was misused when waiting for a pending double offer
	- https://github.com/gammonx/gammonx-server/issues/21
