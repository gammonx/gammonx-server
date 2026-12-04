# Stateless game server implementation plan

Matchmaking records, live match sessions and turn deadlines must survive a process restart once the durable provider is enabled. Implement each step behind the existing server entry points. The completion checks use in-memory repositories, DynamoDB Local and independent server processes. They can run before the AWS deployment decision.

### Provider selection and ownership

| `GAME_SERVICE__CACHE_TYPE` | Game server dependency injection | Cache provider |
| --- | --- | --- |
| `LOCAL` (default when unset) | Existing in-memory matchmaking, session and deadline implementations | Process memory |
| `DISTRIBUTED` | Provider implementations backed by a dedicated lobby HTTP client | API Gateway routes handled by `GammonX.Lambda`, which accesses the live DynamoDB table |

Keep `IRepositoryClient` and `ApiGatewayClient` dedicated to historical data, including the ratings used by ranked matchmaking. Use `ILobbyClient` and its HTTP implementation in the game server's `Services/distributed` directory. The game server calls domain operations through this client for **every** cache access, including background work and recovery. Lambda owns table configuration, provisioning, item mapping, index queries and conditional transactions. The game server needs the gateway endpoint; only Lambda needs access to the cache table. This storage API is independent of the deployment decision for client connections and event delivery.

Select providers independently of authentication. The existing `TEST_ENVIRONMENT` switch is used by integration tests; the server selects Cognito using its Cognito configuration. Exercise distributed mode locally through the Lambda API boundary and DynamoDB Local. Keep live games on `LOCAL` until the complete distributed provider passes the step 8 cutover checks.

### 1. Define repository contracts and capture existing behavior

- [x] Extract async interfaces for matchmaking, match session access and turn registration. Preserve detached reads, isolated working copies, explicit commit/removal and player-to-match lookup from [LocalMatchSessionRepository](../../src/GammonX/GammonX.Server/Services/local/LocalMatchSessionRepository.cs). Separate live connection lookup and event delivery from session mutation. Replace concrete repository and matchmaking casts in callers, including metrics.
- [x] Supply memory implementations with one shared player participation reservation across normal, ranked and bot modes. Preserve immediate bot join, status polling by either queue ID, cancellation and participant-only match lookup. A retry of the same join returns the original outcome.
- **Completion check.** Start the server with its existing configuration. Exercise join, poll, cancel, play and reconnect using the current payloads. Extend `MatchesControllerTests`, `MatchmakingServiceTests`, `RankedBotMatchmakingTests` and `MatchSessionRepositoryTests` to cover the new contracts.

### 2. Create the independent cache table

- [x] Configure the additional table with `AWS__DYNAMODB_CACHE_TABLENAME`. Either table can be provisioned independently. Configuring both requires distinct names. Ratings use `AWS__DYNAMODB_TABLENAME`. The game server uses its memory providers until the three durable repositories are ready for cutover.
- [x] Define keys for tickets, player reservations, lobbies, session revisions and per-player turn registrations. The sparse `GSI1` groups pending tickets by normalized queue, expiring lobbies by start deadline and turn registrations by next due time. Each query returns a page and a continuation key. Strong primary-key reads and conditional transactions verify candidates.
- **Completion check.** Exercise neither table, either table alone and both together. Run initialization twice and concurrently. Verify records land in the intended table and the cache schema supports each lookup.
- **Provisioning.** Normal Lambda startup checks each configured table, creates missing tables, validates their schemas and waits for their indexes before accepting invocations. A shared repository routes reads and writes using the item factory and the configured table names.

### 3. Persist queue, participation and lobby transitions

All four increments are implemented. The [handover](#agent-handover) records the API contract, configuration and verification commands.

1. **Define the API contract.** Specify join/resume, participant-bound status and cancellation, candidate and expired-lobby paging, conditional pairing, lobby lookup and retirement, and fenced participation release. Define DTOs, opaque continuation tokens and outcomes for missing, expired, already matched and conflicting requests. Specify which operations require the game service identity and which also require a verified player identity. Workers must be able to authenticate without a player session.
2. **Implement the Lambda operations.** Register the routes and handlers through `LambdaFunctionFactory` and expose them through API Gateway. Implement the transitions below with the shared DynamoDB repository. Each transition that updates multiple items must complete in one Lambda-side transaction. Exercise route dispatch, authorization, conditions and replay against DynamoDB Local.
3. **Implement the server client and provider.** Map the HTTP outcomes to the existing matchmaking contracts. Follow continuation tokens, propagate cancellation and distinguish a lost response from a rejected condition. Reconcile ambiguous writes using the original request identity before retrying. Keep player and bot rating lookups on the storage client. Verify the HTTP client against the Lambda request and response contracts.
4. **Wire the cache selector.** Bind `GAME_SERVICE__CACHE_TYPE` at startup. Select the same matchmaking provider for controllers, keyed mode services, hub lookups, cleanup and workers. Reject unsupported values and fail startup for missing distributed endpoint configuration. Test unset, explicit `LOCAL`, `DISTRIBUTED` and invalid values. Step 3 exercises distributed matchmaking in isolation; steps 5 and 6 extend the same selector to sessions and deadlines.

The transitions must meet both requirements below.

- [x] Atomically enqueue and reserve the player. Pairing conditionally claims live tickets, publishes one lobby and updates tickets and reservations together. Direct bot joins reserve only the player. Record immutable participant IDs and bot settings in the lobby. Preserve ordered normal matching, ranked widening windows, preference for a player over a bot and the existing bot fallback.
- [x] Bind join, poll and cancel to the caller. Renew a pending ticket only while live. Condition cancellation and the 30-second inactivity expiry on the ticket being pending. Fence cleanup by participation ID so a delayed operation cannot release a newer reservation. Retain the five-minute pre-start deadline from lobby creation.
- **Completion check.** Run two independently configured game service instances against the same Lambda API and DynamoDB Local table. Race enqueue, pairing, cancellation and expiry. Both paired tickets resolve to one match. Replay a committed request after dropping its HTTP response and verify the original outcome. Cover simultaneous participation attempts across modes, shared bot reuse and rejection of another player's poll or cancel. Run the same behavioral cases with the local provider.

### 4. Round-trip a playable match session

- [x] Define the snapshot contract exchanged by the session HTTP client and Lambda. Verify the serialized request and response sizes against the gateway and Lambda payload limits as well as the DynamoDB item limit.

- [x] Add a persistence DTO and explicit mapping in both directions for each concrete match and game variant. Inventory state used by the next command, including board, score, player claims, turn, rolled and remaining dice, move/undo state, cube, game sequence, histories and bot identity. Keep runtime services and connection handles outside the snapshot. Rehydrate through the appropriate factories without generating new IDs, rolls or timestamps.
- [x] Bound record size. Store growing game history in keyed chunks and publish a consistent revision reference when a snapshot spans items.
- **Completion check.** For backgammon, Tavla and Tavli, including Plakoto, read a committed session from a fresh repository and execute the next legal command. Compare its result with the memory implementation. Include pending undo, cube response, game transition and a long match whose history spans items.

### 5. Implement concurrent session updates and lifecycle cleanup

- [x] Register a distributed match session repository that calls the session client for create, read, commit and remove. Implement those operations in Lambda. Condition commits on the expected revision and lifecycle state. Return a conflict for stale commands and re-read through the API after an ambiguous write. Identify each logical mutation across retries, especially dice rolls, bot moves and terminal outcomes.
- [x] Migrate hub commands, bot callbacks, reconnect reads and lobby cleanup to the repository interface. At match start, update the session and lobby state together. Preserve player reservations through play. On termination, retire the session, release only its reservations and durably record pending result publication with a stable ID. Retry publication idempotently. Emit client events after commit through the existing delivery interface.
- **Completion check.** Two repository instances race start against lobby expiry, moves against each other and removal against a stale commit. Restart between commit and publication. Verify one resulting state, one logical result and successful participant lookup after lobby removal. Cover `LobbyCleanupTests` and the existing hub integration tests.

### 6. Persist turn deadlines alongside state changes

- [x] Register the distributed deadline provider under the same cache selector. Extend the Lambda lifecycle operations so a single API request can change session or lobby state and its registrations atomically.
- [x] Replace cancellation-token identity in [the turn scheduler](../../src/GammonX/GammonX.Server/Services/hub/MatchLifecycleService.Deadlines.cs) with a durable registration generation. Store match ID, player ID, action, optional game ID and turn number, warning and expiry instants, warning status and next due time. Allow simultaneous obligations for different players. Use the lobby as the validity check for a pre-session join deadline.
- [x] In the same transaction as the relevant lobby or session change, create, replace or remove the affected registrations. Mark disconnect suppression or invalidate the registration durably before acknowledging disconnect. On reconnect, follow the current re-registration rules. On completion or abandonment, invalidate every outstanding turn registration. Keep the existing time limits, bot exclusions and warning semantics.
- **Completion check.** Using the existing deadline test clock, verify each obligation, simultaneous player deadlines, replacement, cancellation, disconnect/reconnect and terminal cleanup. A fresh reader sees the committed state and matching registrations after a simulated failure. Shutting down a process preserves outstanding deadlines.

### 7. Recover and execute due turn work

- [x] On startup and periodically, page through due registrations through the session cache API. Lambda queries the index and conditionally claims the current generation and obligation. Use a bounded, recoverable claim for warning delivery, resolve the current recipient through the delivery interface and suppress warnings after expiry. Give retried warning events a stable identity.
- [x] At expiry, condition one transaction on the current generation, due time, valid lobby/session revision and outstanding obligation. Apply the existing timeout action and retire or replace the registration together. Retry conflicts against current state. A failed worker leaves due work discoverable. TTL is reserved for eventual record cleanup.
- **Completion check.** Extend `TurnTimerIntegrationTests` with two workers and a controlled clock. Stop one before warning, between warning and expiry, and during timeout processing. Verify original deadlines, no forfeiture after a superseding move or disconnect, and one timeout effect when both workers wake late. Cover both a pre-session join and an active game.

### 8. Verify and rehearse provider cutover

- [ ] Run the same repository contracts with both cache settings and an end-to-end flow through the current HTTP and hub interfaces. Run the distributed game servers with gateway access only and verify that Lambda performs all live-table operations. Restart the server mid-match, reconnect, restore the board, complete a turn and observe a previously scheduled deadline. Verify completed results and ratings continue to use their existing table.
- [ ] Measure session sizes, commit conflicts, due-work lag and retries under representative play. Rehearse switching providers at a quiescent boundary: stop admissions, finish or expire outstanding tickets, lobbies, matches and associated work, switch all state consumers together and resume. Use the same boundary for rollback so the memory provider cannot silently strand durable matches.
- **Completion check.** Demonstrate a full match, restart recovery, concurrent deadline processing and a forward/backward provider switch without duplicate results or stranded participants. Record observed limits before enabling the durable provider for live games.

### Agent handover

**Resume at step 8.** `GAME_SERVICE__CACHE_TYPE` selects the session, matchmaking and deadline providers together. Distributed hosts use the session HTTP client to scan for and process due turn work.

#### Step 7 due turn work

The [connection guide](../disconnect.md#distributed) documents worker recovery and SignalR delivery. The [cache schema](../dynamodb-cache-table.md#turn-deadlines-and-presence) documents discovery, warning claims, and fenced timeout transactions.

[SessionTests.DueWork](../../src/GammonX/GammonX.Lambda.Tests/SessionTests.DueWork.cs) exercises workers through the session HTTP client, Lambda dispatcher, and DynamoDB Local. It covers paging, host stops before warning and during warning or timeout processing, original join expiry, a race between two late workers, and timeout conflicts with a move or disconnect. [TurnTimerIntegrationTests](../../src/GammonX/GammonX.Server.Tests/Integration/TurnTimerIntegrationTests.cs) verifies warning and expiry through SignalR with the local provider and a controlled clock.

#### Step 6 deadline registration

The [cache schema](../dynamodb-cache-table.md#turn-deadlines-and-presence) documents the registration records, transaction conditions and API routes. The [connection guide](../disconnect.md) covers cancellation, reconnect, host shutdown and process-local delivery.

[SessionTests.Deadlines](../../src/GammonX/GammonX.Lambda.Tests/SessionTests.Deadlines.cs) covers the durable lifecycle with a controlled clock and independent readers. [SessionTests](../../src/GammonX/GammonX.Lambda.Tests/SessionTests.cs) exercises a dropped commit response and a game-server restart through SignalR.

#### Step 5 session lifecycle

Session mutations carry the expected head revision and a unique request ID. Revision zero creates the first snapshot. Lambda binds the request ID to the command and its arguments in a transaction receipt. The client retries with the same snapshot and request ID, then checks the receipt if the response remains ambiguous. The session API returns a conflict on a stale revision. The hub reports the failed command and offers match and game state refresh commands.

The start transaction retires the lobby while retaining its human reservations. Expiry and pre-start abandonment remove the lobby, any session and its reservations together. Terminal commits fence later writes, clear participant lookups and release reservations assigned to that match. A participant can reconnect through the committed session after the lobby is retired.

Each result publication has a stable ID and references its immutable session revision. The distributed worker pages pending publications at startup and every five seconds. It acknowledges a publication after its work queue sends succeed. Delivery can repeat after an interruption, with the same game, match, stats and rating identities used by the existing historical consumers.

[SessionTests](../../src/GammonX/GammonX.Lambda.Tests/SessionTests.cs) exercise competing repositories against the Lambda dispatcher and DynamoDB Local. They race start with lobby expiry, race competing moves and removal, drop commit responses, retry partial publication from a fresh repository and reconnect through SignalR after stopping a game server process.

#### Step 4 snapshot format

The session state extends the shared match and game payloads with the state required by the next command. Each round stores the board from its active player's perspective, including Plakoto pins and cube ownership. The factory uses the inversion flag to restore the canonical board. History events and undo steps use canonical coordinates. Human connection handles are resolved locally after loading.

The session client sends JSON envelopes with base64-encoded state and history to `/session/{operation}`. It stages each game's chronological history through `write-history` in chunks of up to 1,024 events, starting with the tail. Each SHA-256 address covers the events and the next chunk's address. Both the serialized match document and each history chunk are limited to 256 KiB before base64 encoding. DynamoDB stores the encoded strings. Existing raw JSON session records cannot be loaded. A `commit` verifies the referenced histories and atomically publishes the revision, participant lookups and active-session count. A reader calls `read` once and follows that revision's immutable references with `read-history`. The `player` and `count` operations expose the committed indexes.

Session removal stores the negated retirement revision in the head. The head permanently fences the retired match ID. A replay with the original request ID reads the original transaction receipt.

#### Step 3 API and configuration

The game server selects matchmaking with `GAME_SERVICE__CACHE_TYPE`. For `DISTRIBUTED`, set `REPOSITORY__BASEURL` on the server. HTTPS is required outside loopback. The local stack bootstrap configures the gateway and server. Lambda uses `AWS__DYNAMODB_CACHE_TABLENAME`. Ranked player and bot ratings continue through the storage repository client.

All routes below use HTTP POST. For player operations, the game server verifies the authenticated player's claim against the public request and supplies `X-GammonX-Player` to Lambda. Local and distributed matchmaking use the same game-service authentication policy. Lambda trusts the game server to supply the player identity. Production deployments must restrict direct access to the lobby routes to trusted callers.

| Route under `/lobby/` | Operation |
| --- | --- |
| `join`, `resume` | Atomically admit or resume a player in the normalized queue. Resume alone returns missing when a new admission is needed. A direct bot admission also creates its lobby. |
| `status`, `cancel` | Look up the caller's own ticket or match. A live pending ticket can be renewed or conditionally cancelled. Both routes also return an existing match assignment. |
| `candidates`, `lobbies` | Page through one normalized player queue or the lobby expiry index. Carry the opaque cursor forward with the same query and inclusive cutoff. |
| `pair`, `expire` | Claim the supplied pending tickets or remove an inactive ticket. Lambda rechecks liveness, eligibility and the current reservation. |
| `lobby`, `participation` | Look up a pre-start lobby by match or ticket ID, or check whether a player has a pending ticket or pre-start lobby. |
| `retire`, `release` | Retire a lobby while retaining reservations at start, or release its players atomically on abandonment. A supplied expiry cutoff also checks Lambda's clock. Release a single reservation only when its ticket or assigned match still matches the supplied ID. |

The wire types are in [LobbyContracts.cs](../../src/GammonX/GammonX.Models/Contracts/cache/matchmaking/LobbyContracts.cs). HTTP 200 carries success or an existing match. HTTP 404 means missing or owned by another player, 410 means an observed pending ticket has expired, and 409 means conflicting state or request identity. Invalid input returns 400 and missing credentials return 401. Exhausted transport retries reach the public API as 503.

Successful admission, resume, pairing, cancellation, expiry, retirement and release transactions include a receipt keyed by the server-generated request ID and bound to the operation, actor and arguments. Replaying that storage request returns its committed result, including after a newer reservation replaces the original. Receipts are retained for the life of the table. Public join retries without a storage request ID resume the player's current participation. Poll retries reuse the original poll instant. Lambda advances inactivity from its own clock only when it accepts a newer poll.

Workers enumerate the supported variant, mode and match-type combinations after restart and follow every discovery page. The normal worker also discovers expired lobbies across modes and refreshes the lobby-count gauge every 30 seconds. Both server instances may discover the same candidate. The conditional transaction chooses the winner.

#### Verification

The step 3 completion run passed 185 server tests, 41 Lambda tests and 36 DynamoDB tests. The solution build and whitespace checks also passed.

[DistMatchmakingTests](../../src/GammonX/GammonX.Lambda.Tests/DistMatchmakingTests.cs) launch independent game server processes against one loopback HTTP adapter for the production Lambda dispatcher and a uniquely named DynamoDB Local table. Coverage includes a dropped committed HTTP response, replay after release, competing joins, pairing versus cancellation, expiry versus renewal, paging, caller isolation, bot reuse, ranked ratings and recovery by a fresh worker. Run DynamoDB Local at `http://127.0.0.1:8000` before these checks.

```powershell
dotnet test src/GammonX/GammonX.Lambda.Tests/GammonX.Lambda.Tests.csproj --filter "FullyQualifiedName~DistMatchmakingTests|FullyQualifiedName~DynamoDbStartUpTests"
dotnet test src/GammonX/GammonX.Server.Tests/GammonX.Server.Tests.csproj --filter "FullyQualifiedName~MatchmakingConfigurationTests|FullyQualifiedName~LobbyClientTests|FullyQualifiedName~MatchesControllerTests|FullyQualifiedName~MatchmakingServiceTests|FullyQualifiedName~RankedBotMatchmakingTests|FullyQualifiedName~LobbyCleanupTests"
dotnet test src/GammonX/GammonX.DynamoDb.Tests/GammonX.DynamoDb.Tests.csproj --filter "FullyQualifiedName~DistCacheItemTests|FullyQualifiedName~DynamoDbRepositoryTests"
git diff --check
```

<details>
<summary>Starting notes from the step 2 handover</summary>

**Resume at step 3, increment 1.** Steps 1 and 2 provide the local behavior and DynamoDB schema. The earlier attempt to connect the game server directly to DynamoDB was reverted. The cache selector, lobby HTTP client and cache Lambda routes are planned work. The decision about real-time deployment (ALB only, API Gateway with a SignalR replacement, or ALB with Redis/ElastiCache) remains open. Using API Gateway for the storage API does not select a real-time deployment.

#### Where to make the next changes

| Area | Existing entry points and handover notes |
| --- | --- |
| Game server DI | [Program.cs](../../src/GammonX/GammonX.Server/Program.cs) registers keyed matchmaking services per mode, an unkeyed composite, workers and a lobby-count metric. Controllers resolve keyed services; the hub and lifecycle services resolve the composite. Verify both paths select the same state. Keep metric collection from issuing synchronous HTTP requests. |
| Storage HTTP client | [RepositoryServiceExtensions.cs](../../src/GammonX/GammonX.Server/Extensions/RepositoryServiceExtensions.cs) uses `REPOSITORY__BASEURL` and selects `SimpleRepositoryClient` when it is absent. Keep that behavior for historical data. The lobby client uses the same gateway URL. A distributed startup configuration error must surface before workers accept work. |
| Lambda API | [LambdaFunctionFactory.cs](../../src/GammonX/GammonX.Lambda/Services/LambdaFunctionFactory.cs) dispatches by HTTP method and path. Register handlers as keyed services in [Startup.cs](../../src/GammonX/GammonX.Lambda/Startup.cs). [Program.cs](../../src/GammonX/GammonX.Lambda/Program.cs) currently returns HTTP 200 for every non-null handler result, 404 for an unknown route and 500 for exceptions. Decide how clients distinguish domain conflicts and missing records, and test the serialized gateway response as well as the handler. Preserve existing historical responses. |
| Lambda storage | The [six cache records and their factories](../../src/GammonX/GammonX.DynamoDb/Items/cache) own the key formats. Use `ReadAsync<T>` for a strongly consistent exact-key read and `QueryIndexPageAsync<T>` for discovery. Pass the formatted partition from `QueueTicketItem.QueuePartition` and advance through `LastEvaluatedKey`. The GUID-only `GetItemsByGSIPKAsync<QueueTicketItem>` supplies one argument to a three-part key format and throws. Raw conditional transaction actions must carry the configured cache table name inside Lambda. [Repository implementation](../../src/GammonX/GammonX.DynamoDb/Repository/DynamoDbRepository.cs) |

#### Behavior to preserve at the API boundary

- **Ownership and retry identity.** One player can hold one pending ticket or active match across all modes. A retry for the same normalized queue returns the original outcome. A different queue conflicts. Both participants can locate the same lobby via their respective tickets; knowing another player's ticket does not authorize polling or cancellation. Starting play retires the lobby while retaining the player reservations. Fence later release by the original ticket or match ID. [Local participation rules](../../src/GammonX/GammonX.Server/Services/local/LocalMatchParticipation.cs) · [Public controller](../../src/GammonX/GammonX.Server/Controllers/MatchesController.cs)
- **Matching order and ratings.** Normal and ranked player queues ignore requested bot difficulty. Normal matches in FIFO order. Ranked prefers an eligible player using the smaller of the two players' rating windows: 50 points before 5 seconds, 100 before 15, 200 before 30 and 400 thereafter. The default player rating is 1200. If no player qualifies, choose the closest finite, recorded bot rating with stable level ordering. With no recorded bot ratings, the fallback thresholds are 1000, 1200 and 1500 for Easy, Medium, Hard and Expert. Direct bot joins return a match immediately and bots can play concurrent matches. [Ranked matcher](../../src/GammonX/GammonX.Server/Services/local/LocalRankedMatchmakingService.cs) · [Bot matcher](../../src/GammonX/GammonX.Server/Services/local/LocalBotMatchmakingService.cs)
- **Discovery and expiry.** Pending tickets are indexed by enqueue time, while inactivity is measured from the last successful renewal. A fresh ticket near the front of a page does not establish that later tickets are fresh. Define how workers discover normalized queue partitions after restart and exhaust their pages. Recheck liveness in the write condition, including when racing renewal with expiry. When rebuilding a lobby, retain its original five-minute deadline; the existing in-memory constructor timestamps a new instance at construction. [MatchLobby](../../src/GammonX/GammonX.Server/Models/MatchLobby.cs) · [Cleanup service](../../src/GammonX/GammonX.Server/Services/local/LobbyCleanupService.cs)

#### Decisions to settle in the first contract tests

1. Specify the service identity used by autonomous workers, how the game server conveys a verified player identity, and which gateway routes each identity can call. An authenticated player must not be able to invoke an internal pairing or cleanup command by supplying a player ID in the body.
2. Specify the identity and lifetime of each retriable mutation. Test a lost response after commit and a delayed retry after the player's original reservation has been released and replaced. The current ticket stores mode, variant and match type, while direct-bot difficulty lives on the lobby. Define how a retried direct join is compared with the original request after lobby retirement.
3. Choose the live endpoint configuration, error mapping and continuation-token format. Keep AWS attribute maps and physical table names inside Lambda. Cover timeout, conditional conflict and replay separately so a transient HTTP failure cannot cause a second logical match.

#### Verification baseline

Use the .NET 10 SDK and run from the repository root. The previous step 2 run passed 36 focused DynamoDB tests and 35 focused Lambda tests. Those results predate step 3. The startup fixture creates and removes uniquely named tables in DynamoDB Local at `http://127.0.0.1:8000`. It covers all four table configurations, repeated and concurrent startup, schema rejection, routing, pagination and conditional rollback.

```powershell
dotnet test src/GammonX/GammonX.DynamoDb.Tests/GammonX.DynamoDb.Tests.csproj --filter "FullyQualifiedName~DistCacheItemTests|FullyQualifiedName~DynamoDbRepositoryTests|FullyQualifiedName~PlayerRatingCalculationTests"
dotnet test src/GammonX/GammonX.Lambda.Tests/GammonX.Lambda.Tests.csproj --filter "FullyQualifiedName~DynamoDbStartUpTests|FullyQualifiedName~PlayerStatsUpdatedLambdaHandlerTests|FullyQualifiedName~PlayerRatingUpdatedHandlerTests|FullyQualifiedName~GetPlayerRatingChangeTests|FullyQualifiedName~RecordedPlayerRatingTests"
dotnet test src/GammonX/GammonX.Server.Tests/GammonX.Server.Tests.csproj --filter "FullyQualifiedName~MatchesControllerTests|FullyQualifiedName~MatchmakingServiceTests|FullyQualifiedName~RankedBotMatchmakingTests|FullyQualifiedName~LobbyCleanupTests"
git diff --check
```

Add the new route, client and distributed race tests to the relevant filters as each increment lands. The existing DynamoDB Local startup fixture calls the storage repository directly. The step 3 completion check must additionally exercise the game server HTTP client, Lambda dispatch and the cache table together, including a committed write whose response is lost.

</details>
