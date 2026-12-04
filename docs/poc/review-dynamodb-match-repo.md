# Review: `dynamodb.match.repo` branch

Review of the `dynamodb.match.repo` branch against `main` (245 files, roughly
+12.4k / −2.9k lines). The branch lets the game service use either LOCAL
(in-memory) or DISTRIBUTED (DynamoDB-backed) caching, selected by
`GAME_SERVICE__CACHE_TYPE`. Line references point at the branch head
`6b40dbe`.

The review read code only and did not change anything. Each finding was checked
against the code, except where it is marked *plausible*.

## Summary

- **LOCAL mode:** the refactor keeps `main`'s behavior, apart from the
  deliberate participation change in [M5](#m5-local-a-matched-player-who-never-connects-is-locked-out-for-up-to-5-minutes).
- **DynamoDB cache repositories:** the transactions are sound. Conditional writes,
  replay of retried requests and the session revision check are all correct.
- **DISTRIBUTED mode is not production-ready.** It has no authentication on the
  cache endpoints ([H1](#h1-cache-endpoints-have-no-authentication)), concurrent
  commands on one match fail ([H2](#h2-concurrent-commands-on-the-same-match-fail-in-distributed-mode)),
  and a disconnect can leave a match stuck ([H3](#h3-a-disconnect-can-leave-a-match-stuck-for-good)).

## Test run

Command: `dotnet test src/GammonX/GammonX.sln`, run with the local docker
containers up.

| Assembly | Result |
|---|---|
| GammonX.Models.Tests | 66 passed |
| GammonX.Engine.Tests | 665 passed |
| GammonX.DynamoDb.Tests | 126 passed |
| GammonX.Mars.Server.Tests | 43 passed |
| GammonX.Mars.NN.Tests | 1345 passed, 5 skipped |
| GammonX.Server.Tests | 1098 passed, **3 failed** |
| GammonX.Lambda.Tests | 136 passed, **1 failed** |

Re-run on their own, both failing classes passed (6/6 each). The failures depend
on load and timing:

- **`ApiGatewayRepositoryTests` (3 tests).** The LocalStack Lambdas were still
  cold-starting while the whole suite ran in parallel, and the calls returned
  `null`. The gateway answers correctly when called later.
- **`DistMatchmakingTests.DiscoveryPaginatesAndExpiredTicketsCannotBeRenewedOrPaired`.**
  `AdjustableClock` is real time plus an offset
  ([DistMatchmakingStub.cs:304](../../src/GammonX/GammonX.Lambda.Tests/DistMatchmakingStub.cs#L304)).
  The test spends wall-clock time on 34 joins and two pages, then advances the
  clock by 20 s against the 30 s `LobbyRules.Inactivity` window. Under load,
  ticket 0 had already expired, so the renewal at line 289 returned `Expired`.
  - [ ] Freeze the clock's base time so the test is deterministic.

## High

### H1. Cache endpoints have no authentication

- **Where:**
  - [LobbyHandler.cs:30](../../src/GammonX/GammonX.Lambda/Handlers/api/cache/LobbyHandler.cs#L30)
    takes the player identity from the `X-GammonX-Player` header.
  - [SessionHandler.cs](../../src/GammonX/GammonX.Lambda/Handlers/api/cache/SessionHandler.cs)
    does not check the caller at all.
  - [stack-init.sh](../../scripts/stack-init.sh) attaches the methods with
    `--authorization-type NONE`.
  - [CacheHttpClient.cs](../../src/GammonX/GammonX.Server/Services/distributed/CacheHttpClient.cs)
    sends no credentials or signature.
  - The routes sit on the same API Gateway as the client-facing routes
    ([LambdaFunctionFactory.cs](../../src/GammonX/GammonX.Lambda/Services/LambdaFunctionFactory.cs)).
- **Scenario:** anyone who can reach the API stage can:
  - join or cancel as any player;
  - pair arbitrary tickets, or release and retire other players' reservations and lobbies;
  - `commit` a forged `SessionState` with a chosen winner, which creates a
    terminal result that feeds stats and ratings;
  - remove live sessions, or acknowledge pending result publications so they are dropped;
  - read any session, history or participation record.
- **Status:** *plausible* for production. The production gateway configuration
  is not in the repository.
- **Resolution (service-to-service IAM auth; the client token is not forwarded):**
  - [x] The game service signs every cache request with SigV4
        ([AwsSigV4Handler.cs](../../src/GammonX/GammonX.Server/Services/distributed/AwsSigV4Handler.cs)),
        including the `X-GammonX-Player` header. `REPOSITORY__REGION` turns it on.
        Credentials come from the AWS SDK default chain.
  - [x] Outside `Development`, `DISTRIBUTED` refuses to start without signing,
        unless the gateway is on a loopback host
        ([MatchmakingServiceExtensions.cs](../../src/GammonX/GammonX.Server/Extensions/MatchmakingServiceExtensions.cs)).
  - [x] `stack-init.sh` creates the `lobby` and `session` routes with `AWS_IAM`,
        and Docker Compose configures signing.
  - [x] Tests cover the signer (AWS documentation example, session token, signed
        player header) and the startup rules (`AwsSigV4HandlerTests`,
        `MatchmakingConfigurationTests`).
  - [x] The trust boundary is documented in
        [matchmaking-lobby.md](../matchmaking-lobby.md#cache-api-access).
  - [ ] Infrastructure (outside this repository): `AWS_IAM` on both routes and
        `execute-api:Invoke` for the game service task role; tracked in
        [terraform-updates.md](./terraform-updates.md).
  - [ ] Not verified: whether LocalStack 4.4 (community) enforces `AWS_IAM`. A
        game service started from the IDE against LocalStack sends unsigned
        requests unless `REPOSITORY__REGION` and AWS credentials are set.

### H2. Concurrent commands on the same match fail in DISTRIBUTED mode

- **Where:** [DistMatchSessionRepository.cs:45](../../src/GammonX/GammonX.Server/Services/distributed/DistMatchSessionRepository.cs#L45)
  (`AcquireStateAsync`) and [:203](../../src/GammonX/GammonX.Server/Services/distributed/DistMatchSessionRepository.cs#L203)
  (`CommitAsync`).
- **Cause:** the distributed lease is optimistic. It has no per-match lock and
  no retry, and a conflicting commit throws `InvalidOperationException`.
  `LocalMatchSessionRepository` serializes the same commands with a per-match
  `SemaphoreSlim`.
- **Scenario (`StartMatch`):**
  1. Both players send `StartMatch` at the same time.
  2. Both leases read the same revision, in which no start roll is set yet.
  3. Each player sets only their own roll, so both take the "waiting for
     opponent" branch ([MatchLobbyHub.cs:574](../../src/GammonX/GammonX.Server/MatchLobbyHub.cs#L574)).
  4. One commit fails. That player gets `START_MATCH_ERROR` and their roll is
     lost. The other player waits until the turn timer expires.
- The same race affects `JoinMatch` ([MatchLobbyHub.cs:420](../../src/GammonX/GammonX.Server/MatchLobbyHub.cs#L420)),
  and a move racing the deadline worker.
- **Coverage:** none. The hub flows in `SessionTests.cs` and
  `SessionTests.Cutover.cs` send join and start one after the other.
- **Resolution:**
  - [x] `DistMatchSessionRepository` serializes leases per match within one
        game server, and loads the session only after the previous lease is
        disposed.
  - [x] A commit that loses a revision race throws `MatchSessionConflictException`.
        Its `BeforeFirstCommit` flag tells whether the lease had committed
        anything yet.
  - [x] `JoinMatch`, `StartMatch` and `StartGame` repeat the command with a
        fresh lease (up to 3 attempts) when their first commit conflicts
        (`RunWithConflictRetryAsync` in `MatchLobbyHub`). Their first commit
        comes before any client notification, so a retry cannot apply anything
        twice.
  - [x] Tests: `SessionTests.BothPlayersCanJoinAndStartConcurrently` (one game
        server and two game servers; failed before the fix) and
        `DistMatchSessionRepositoryTests`.
- **Other commands (done):** every command that changes the match now uses the
  same retry.
  - [x] Reviewed each command. `Roll`, `Move`, `UndoMove`, `EndTurn`,
        `ResignGame`, `ResignMatch`, `OfferDouble`, `AcceptDouble` and
        `DeclineDouble` all commit before they notify clients or call the bot,
        so they are wrapped like `JoinMatch`. A conflict after an earlier
        commit, such as in the bot turn that follows `EndTurn`, is not retried
        and reaches the client as before.
  - [x] `MoveAsync` no longer overwrites its `from`/`to` parameters when
        converting a black player's move, so a second attempt converts the
        client's move again instead of the already converted one.
  - [x] `ResignMatch` on an unstarted distributed match raises a retryable
        conflict when the lobby removal fails. The next attempt reloads and
        either resigns the now-started match or reports that the match is gone.
  - [x] A dedicated conflict error code is not needed: after three attempts the
        command's error event says the match "was changed concurrently", and it
        already lists `GameState` and `MatchState` as the next allowed commands.
  - [x] Test: `CommitConflictRetryIntegrationTests` injects conflicts into the
        hub's commits. One conflict is retried and the command succeeds; three
        conflicts, or one after an earlier commit, end in `RESIGN_GAME_ERROR`
        with the match unchanged.
  - Not retried: `OnConnectedAsync` and `OnDisconnectedAsync` update presence,
    connections and timers before they commit. Their conflict handling belongs
    to [H3](#h3-a-disconnect-can-leave-a-match-stuck-for-good).
  - [ ] Re-check this once SignalR scale-out lets players of one match use
        different game servers, because conflicts between player commands then
        become normal.
- See also [M6](#m6-simultaneous-re-rolls-after-a-tied-opening-roll-fail), a
  related issue in the opening roll that is not caused by commit conflicts.

### H3. A disconnect can leave a match stuck for good

- **Where:** [MatchLobbyHub.cs](../../src/GammonX/GammonX.Server/MatchLobbyHub.cs)
  (`OnDisconnectedAsync`),
  [MatchLifecycleService.Deadlines.cs](../../src/GammonX/GammonX.Server/Services/hub/MatchLifecycleService.Deadlines.cs),
  and [SessionRepository.Deadlines.cs](../../src/GammonX/GammonX.DynamoDb/Repository/cache/SessionRepository.Deadlines.cs).
- **Cause:** when a player goes offline, the Lambda pauses the match and deletes
  all of its turn registrations. After that, only the in-memory grace timer on
  the instance that saw the disconnect can end the match.
- **Scenario A:** the instance stops or crashes during the 30 s grace window.
  `StopAsync` cancels the timer, and no durable deadline is left.
- **Scenario B:** the grace-expiry commit conflicts, for example because the
  opponent acts at the same moment. The timer has already been used up, the
  commit throws, and nothing retries.
- **Result:** in both cases the session and both players' reservations stay
  forever. Re-queueing fails with `Conflict` until someone reconnects or resigns.
- **Resolution:**
  - [x] A disconnect now writes a durable `Reconnect` registration for the
        absent player instead of only deleting the turn registrations
        (`SessionRepository.Deadlines.cs`). It expires after the player's
        remaining grace period, which the game server sends with the presence
        change (at most 30 s). A reconnect before expiry replaces it; a
        reconnect after expiry is rejected.
  - [x] `DistTurnDeadlineWorker` on any game server resolves a due `Reconnect`
        registration (`MatchLifecycleService.TryResolveDistributedAbsenceAsync`):
        it abandons an unstarted lobby, resigns the absent player in a started
        match, or ends the match without a result once both players' absences
        have expired. While the opponent is still within their grace period,
        it waits.
  - [x] Lambda accepts the outcome only while the registration is current and
        the player is still disconnected; the no-result removal additionally
        requires two absent human players whose deadlines have both expired.
  - [x] A resolution that loses a commit race is retried with a fresh lease,
        and the registration stays due until it is resolved.
  - [x] Tests in `SessionTests.Absence.cs`: another server resolves the absence
        after the original host is gone; a conflicting resolution is retried;
        both absences end the match without a result; the remaining grace,
        a timely reconnect and a rejected late reconnect. Three existing tests
        now expect the `Reconnect` registration after a disconnect.
  - [x] Only the worker resolves absences in `DISTRIBUTED` mode
        (`ResolveDisconnectExpiryAsync` returns early for a distributed lease).
        The in-memory grace timer only marks the player as away on its host,
        for grace accounting and notifications. Resolution can lag the grace
        period by up to one worker scan (one second).
  - [x] Removed the disconnect fence that only the in-memory path used
        (`SessionDisconnectFence`, `DistSessionCommand.Disconnects`,
        `IDistributedMatchSessionLease.RequireDisconnected`), together with the
        distributed branches of `ResolveDisconnectExpiryAsync` that can no
        longer run. The deadline fence covers the worker's resolution.
  - [x] Test: `ExpiredGraceTimerLeavesTheDistributedAbsenceToTheDeadlineWorker`
        (split from `ConsumingExpiredTimerDoesNotCancelItsDistributedWrite`,
        which expected the in-memory timer to resign the player).
- **Found while testing:** the H2 per-match lock made two Lambda tests hold two
  leases of one match on the same simulated game server, which now waits
  forever. `StartSurvivesLostResponsesAndOnlyOneOfTwoCompetingMovesCommits`
  and `RemovalRacesAStaleCommitAndItsReceiptSurvivesNewParticipation` now take
  the overlapping lease from another simulated server.

## Medium

### M1. The cache HTTP client has no timeout

- **Where:** [MatchmakingServiceExtensions.cs:55](../../src/GammonX/GammonX.Server/Extensions/MatchmakingServiceExtensions.cs#L55)
  and [CacheHttpClient.cs](../../src/GammonX/GammonX.Server/Services/distributed/CacheHttpClient.cs).
- **Cause:**
  - The named client keeps the default 100 s `HttpClient.Timeout`.
  - `CacheHttpClient` retries ambiguous failures, including that timeout, up to
    3 times in total.
  - `GetAsync` and `GetPlayersMatchAsync` pass `CancellationToken.None`.
- **Scenario:** one hung API Gateway or Lambda call blocks a hub invocation for
  about 5 minutes. Later commands from that client queue behind it. The same
  hang stalls the sequential loop of `DistTurnDeadlineWorker` on that instance.
- **Resolution:**
  - [x] The named cache client has a per-attempt timeout
        (`GAME_SERVICE__CACHE_TIMEOUT_SECONDS`, default 5 s).
  - [x] `CacheHttpClient` uses the shared `ResilientExecutor` instead of its own
        loop: `GAME_SERVICE__CACHE_MAX_RETRY_ATTEMPTS` (default 3) attempts with
        exponential backoff from `GAME_SERVICE__CACHE_RETRY_BASE_DELAY_MILLISECONDS`
        (default 100 ms). The overall budget is bounded by attempts x timeout
        plus the backoff, about 15.3 s with the defaults. Startup rejects
        out-of-range values.
  - [x] `IMatchSessionRepository.GetAsync` and `GetPlayersMatchAsync` take a
        cancellation token, and the bot-turn recovery and lobby cleanup callers
        pass theirs.
  - [x] Settings documented in [matchmaking-lobby.md](../matchmaking-lobby.md#cache-request-timeouts-and-retries);
        Docker Compose uses a 10 s timeout for LocalStack cold starts.
  - [x] Tests: a gateway that never answers fails after the configured attempts
        and timeouts, out-of-range settings are rejected
        (`MatchmakingConfigurationTests`), and an ambiguous commit failure is
        reconciled from the mutation receipt (`DistMatchSessionRepositoryTests`).

### M2. The cache table only grows

- Nothing in the cache table has a TTL, and there is no cleanup path for:
  - lobby receipts (one per lobby mutation);
  - `MUTATION#` receipts and `REV#` revision snapshots (one per move);
  - `PAGE#` history pages, including orphans from failed commits;
  - retired session heads.
- Each commit rebuilds the current game's history page from scratch, because
  `GameSessionImpl.Capture` always returns `HistoryHead = null` with the full
  event list. Storage therefore grows roughly with moves² per game.
- **Resolution:**
  - [x] Epoch-seconds `Ttl` attribute; `DynamoDbInitializer` enables TTL on it
        for the cache table only (`CacheRetention`).
  - [x] Receipts (lobby and session mutation) expire 1 day after they are
        written; session heads, revisions, and pages expire 7 days after their
        last write. Instead of setting the TTL at retirement or publication
        acknowledgement, every write sets it: a live session rewrites its head
        and adds a revision on every commit, so only superseded, orphaned, or
        retired items ever reach their expiry. This needs no extra writes.
        A retired head keeps fencing late writes for 7 days.
  - [x] Writing only a new tail chunk would need a different page format,
        because pages are chained forward from a game's first page. With up to
        1024 events per page a game normally fits one page, so the cost was the
        rewrite of every finished game on each commit. The lease now remembers
        the page addresses it read or wrote and skips those writes, so a commit
        writes only the active game's page. The superseded page expires.
  - [x] Tests: `SessionTests.CacheItemsExpireAndFinishedGamesAreNotWrittenAgain`
        (one page write with a finished and an active game; TTL ranges on head,
        revisions, pages and receipts; none on turn registrations) and
        `DynamoDbStartUpTests` (TTL on the cache table only, repeatable).
  - [ ] Infrastructure: enable TTL on `Ttl` for the cache table in Terraform
        ([terraform-updates.md](./terraform-updates.md)).

### M3. A shared session counter causes false 409s under load

- **Where:** [SessionRepository.cs:563](../../src/GammonX/GammonX.DynamoDb/Repository/cache/SessionRepository.cs#L563).
- **Cause:** every session create or remove transaction runs `ADD Total` on the
  single `SESSIONS/COUNT` item. Concurrent transactions conflict on it.
- **Result:** after 8 attempts the request returns `Conflict`, so a legitimate
  match start or end looks like it lost a revision race.
- **Resolution:**
  - [x] The counter is sharded over 16 items (`SESSIONS` / `COUNT#00` to
        `COUNT#15`), with the shard derived from the match ID. It stays inside
        the transaction, so the count stays exact, but two session
        transactions only contend when they hit the same shard. `count` sums
        the shards with one query.
  - [x] When the retry budget is used up and no condition failed (only
        `TransactionConflict`), `SessionRepository` raises a retryable error;
        a failed condition still returns `Conflict` or replays the receipt.
  - [x] `/session/` failures now return 503 with a generic message, like
        `/lobby/`, so the cache client retries them with the same request ID.
  - [x] Tests: `ExhaustedSessionCountContentionIsRetriedInsteadOfReportedAsAConflict`
        (eight injected `TransactionConflict` cancellations, then a successful
        commit) and `SessionCountSumsItsShardsAcrossCreatedAndRemovedSessions`.

### M4. Due-work index keys sit in one partition each

- **Where:** [CacheKeyFactory.cs](../../src/GammonX/GammonX.DynamoDb/Items/cache/factories/CacheKeyFactory.cs).
- **Cause:** `TURN_DUE`, `LOBBY_EXPIRY` and `SESSION_RESULTS` are constant
  index keys. Every move rewrites the `TURN#` row with a new `GSI1SK`.
- **Result:** once that single index partition is throttled, DynamoDB slows
  writes to the base table, so every session commit slows down.
- [x] `TURN_DUE`, `LOBBY_EXPIRY` and `SESSION_RESULTS` are spread over 16
      shards each (`TURN_DUE#07`). The shard comes from the match ID, or the
      request ID for results, so a rewritten item stays in its shard.
- [x] Readers page through the shards in order through one helper
      (`ShardedQuery`). A cursor names the last returned item, whose ID selects
      the shard to resume in, so the cursor contracts are unchanged.
- [x] Queue candidate partitions stay unsharded because matchmaking needs FIFO
      order per queue; they are already split by variant, mode and type.
- [x] Tests: `LobbyExpiryDiscoveryPagesAcrossAllShards`,
      `PendingResultDiscoveryPagesAcrossAllShards`, the existing
      `DueDiscoveryPagesAcrossRegistrationsWithTheSameCutoff` (34 registrations
      over several shards), and pinned shard keys in `DistCacheItemTests`.

### M5. LOCAL: a matched player who never connects is locked out for up to 5 minutes

- **Where:** [LocalMatchParticipation.cs:34](../../src/GammonX/GammonX.Server/Services/local/LocalMatchParticipation.cs#L34)
  and [MatchesController.cs](../../src/GammonX/GammonX.Server/Controllers/MatchesController.cs)
  (cancel refuses once a lobby exists).
- **Scenario:**
  1. A player joins Bot mode, which creates a lobby immediately.
  2. The client crashes or the user backs out before connecting to SignalR.
  3. Every join to another mode returns `JOIN_ERROR` until the lobby expires
     after `LobbyRules.StartTimeout` (5 minutes).
- The same applies to a paired Normal or Ranked player who never connects.
- On `main`, the player could queue again at once.
  `PlayerCanJoinAgainAfterLeavingTheQueue` was replaced by
  `MatchedPlayerCannotJoinAnotherMode`.
- [matchmaking-lobby.md](../matchmaking-lobby.md) documents this as intended.
  It is still the largest user-facing change in LOCAL mode.
- [x] Decided: a participant may cancel an unstarted match.
      `POST queues/{id}/cancel` accepts the ticket or match ID. Before the
      start, it abandons the lobby for both players through
      `LobbyCleanupService.TryCancelUnstartedAsync`, the same cleanup as
      expiry. It works in both modes and retries from fresh state when another
      server committed first. After the start, cancel is still rejected.
- [x] Tests: `MatchedPlayerCanCancelBeforeConnectingAndJoinAnotherMode` (bot
      join, cancel, then a Normal join over HTTP),
      `CancelBeforeStartAbandonsTheLobbyAndReleasesBothPlayers` (all three
      LOCAL modes), `CancelAfterStartIsRejectedAndKeepsTheMatch`, and
      `CancelBeforeStartAbandonsTheDistributedLobbyAndReleasesBothPlayers`
      (lobby only, and both seats claimed). The lookup-race test
      `QueueRequestObservesLobbyPublishedDuringLookup` now expects the cancel
      to succeed.

### M6. Simultaneous re-rolls after a tied opening roll fail

- **Older than this branch:** it happens in `LOCAL` and `DISTRIBUTED` mode alike.
  It was found while testing H2 and is not caused by commit conflicts.
- **Where:**
  - [MatchLobbyHub.cs:526](../../src/GammonX/GammonX.Server/MatchLobbyHub.cs#L526)
    handles the tie: it commits and sends `MatchWaitingForStartEvent` but
    leaves both opening rolls set.
  - [ServerCommands.cs:111](../../src/GammonX/GammonX.Server/ServerCommands.cs#L111)
    and [:134](../../src/GammonX/GammonX.Server/ServerCommands.cs#L134) allow
    `StartMatch` again for either player while both rolls are equal.
- **Scenario:**
  1. Both players roll the same opening value, for example 4 and 4.
  2. Both players re-roll at the same time.
  3. The first re-roll (for example 2) is compared with the other player's
     earlier roll (4), so the match starts at once, without the second
     player's new roll.
  4. The second re-roll is rejected with `START_MATCH_ERROR` ("You cannot
     start the match at this moment"), because the game has already started.
- **Impact:** about one in six matches has a tied opening roll. Whenever both
  clients re-roll quickly, one of them gets an error, and the opening is
  decided by a roll that player made before the tie.
- **Coverage:** the existing hub flows and the new H2 test re-roll one player
  at a time after a tie, so no test covers simultaneous re-rolls.
- [ ] Clear both opening rolls when they tie, so each player must roll again and
      the match starts only when both new rolls exist.
- [ ] Add a test in which both players re-roll at the same time after a tie, in
      `LOCAL` and `DISTRIBUTED` mode. The tie needs a deterministic dice service
      in the test.

## Low

### Distributed runtime

- **Duplicate deadline work:** every instance races every due deadline, and
  each attempt loads the full session with history. If a server's clock runs
  ahead of the Lambda's, the deadline still looks due after re-reading, so the
  worker repeats its retries every second until the clocks agree
  ([DistTurnDeadlineWorker.cs](../../src/GammonX/GammonX.Server/Services/distributed/DistTurnDeadlineWorker.cs)).
- **Publications are retried forever:** every instance processes every pending
  publication every 5 s. This is only correct because the stats and rating
  handlers drop duplicates. A publication that keeps failing has no
  dead-letter path
  ([DistSessionPublicationWorker.cs](../../src/GammonX/GammonX.Server/Services/distributed/DistSessionPublicationWorker.cs)).
- **Connection records leak:** `connections.GetOrCreate` in
  [DistMatchmakingService.cs](../../src/GammonX/GammonX.Server/Services/distributed/DistMatchmakingService.cs)
  creates local `PlayerConnection` records for players connected to other
  instances. The distributed match cleanup never removes them.
- **Different outcome when both players disconnect on different instances:**
  each instance sees only its own grace timer. Whichever expires first loses a
  rated match, where LOCAL mode ends the match without a result.
  - [x] Fixed with H3: only the worker resolves absences, from the durable
        `Reconnect` registrations of both players, so it waits for both and
        ends the match without a result.
- **429 backoff is too short:** retries wait 25 ms and then 50 ms, which does not
  help against API Gateway throttling.
  - [x] Addressed by M1: the backoff is exponential and configurable
        (100 ms, then 200 ms by default).
- **A failed expiry commit aborts reconnect:** if the disconnect-expiry commit
  fails inside `OnConnectedAsync`, the client is registered and marked
  connected but gets neither a state event nor `ForceDisconnectEvent`.
  - [x] No longer applies in `DISTRIBUTED` mode: since H3, `OnConnectedAsync`
        does not commit an expiry there; the deadline worker resolves it.
- **Polling cost:** each instance runs 3 matchmaking workers that call the
  Lambda every 2 s ([MatchmakingWorker.cs](../../src/GammonX/GammonX.Server/Services/matchmaking/MatchmakingWorker.cs)).
  Total traffic grows with the number of instances.

### Lambda and cache contracts

- **Presence generations are not ordered** (*plausible*). `Connected=true` is
  accepted for any generation in
  [SessionRepository.Deadlines.cs](../../src/GammonX/GammonX.DynamoDb/Repository/cache/SessionRepository.Deadlines.cs).
  A retried connect for an older generation can overwrite a newer one, and the
  real disconnect is then rejected.
- **`write-history` writes without checks:** it puts pages into any match
  partition without checking that the match exists or is live.
- **Inconsistent error mapping:**
  - `/session/` exceptions return 500 with `ex.Message`, which exposes internal
    and AWS error text. `/lobby/` returns 503
    ([Program.cs](../../src/GammonX/GammonX.Lambda/Program.cs)).
    - [x] Fixed with M3: `/session/` failures return 503 with a generic message.
  - `SessionHandler` treats only some deserialization exceptions as 400. Others
    become 500, which `CacheHttpClient` then retries as ambiguous.
- **No timeout margin in the handlers:** they cancel at exactly
  `context.RemainingTime`, so the Lambda can be killed before it responds.
  Subtract about 1 s.

### LOCAL API behavior

- **Stale join response:** [MatchesController.cs:49](../../src/GammonX/GammonX.Server/Controllers/MatchesController.cs#L49)
  only maps `AssignedMatchId` for Bot joins. A repeated Normal or Ranked join
  after pairing still returns `WaitingForOpponent` with the old `queueId`.
- **Cancel status changed:** cancelling a ticket that was not polled for 30 s now
  returns 400 instead of 200 `Discarded`, because `FindPendingAsync` removes the
  inactive ticket first.
- **Owner checks are stricter:** status and cancel now require the ticket owner's
  player ID. Clients that send an empty or wrong `PlayerId` get 403 or 400.
  Check that all clients send the real ID.
- **Composite service drops calls:** `LocalCompositeMatchmakingService` does not
  forward `TryFindTicket`, `TouchTicket` or `CleanupExpiredTickets`. Nothing in
  production calls them today, so the risk is in future code.
- **Probably older than this branch:** the invalid-GUID check in `StartMatch`
  ([MatchLobbyHub.cs:479](../../src/GammonX/GammonX.Server/MatchLobbyHub.cs#L479))
  and `ResignMatch` sends an error but does not `return`. The command then
  continues with `Guid.Empty`, which in DISTRIBUTED mode becomes a cache HTTP call.

### Housekeeping

- **Whitespace:** `git diff --check main...HEAD` reports 86 trailing-whitespace
  lines. Most are in `SessionRepository.cs`, `CacheHttpClient.cs`,
  `LobbyRepository.cs`, `LobbyHandler.cs`, `LobbyClient.cs` and
  `MatchSessionClient.cs`.
- **Duplicated constant:** [MatchmakingWorker.cs:60](../../src/GammonX/GammonX.Server/Services/matchmaking/MatchmakingWorker.cs#L60)
  hard-codes `TimeSpan.FromSeconds(30)` instead of using `LobbyRules.Inactivity`.
- **Script output:** `create_api_gateway_zip_lambda` in
  [stack-init.sh](../../scripts/stack-init.sh) now prints the function ARN
  (`--query FunctionArn --output text`), but the caller does not use it.
- **AGENTS.md style:**
  - Property docs on the cache items and on `LocalMatchmakingServiceBase.Participation`
    do not start with "Gets".
  - `DistLease` has expression-bodied methods.
  - Objects are created inside method calls, e.g. in `LobbyRepository.cs`.
  - `ItemType` values are hard-coded strings instead of `ItemTypes` constants.
  - The docs for `IMatchSessionLease.GetPlayerConnectionId` and
    `GetCallingPlayerId` say they return null or `Guid.Empty`, but both
    implementations throw.
- **Docs out of sync:**
  - [dynamodb-cache-table.md](../dynamodb-cache-table.md) says participation
    items do not store `ItemType`, but `DistCacheItemFactory` always writes it.
  - The same doc says session snapshots are stored as JSON strings, but
    revisions are base64.

## Missing tests

- [x] Concurrent `JoinMatch` and `StartMatch` in DISTRIBUTED mode (H2).
- [x] A command that loses a commit race, its retry, and the error the client
      receives when the attempts run out (H2).
- [ ] Both players re-rolling at the same time after a tied opening roll (M6).
- [x] A server instance stopping during the disconnect grace window, and a
      conflicting disconnect-expiry commit (H3).
- [x] Request signing and the startup rules that require it (H1). API Gateway
      rejects missing or forged signatures, so that part is not testable in
      this repository.
- [x] Session client timeouts, and `MutateAsync`'s 5xx retry followed by the
      receipt check (M1).
- [x] Running out of transaction retries in `SessionRepository`, including
      counter contention (M3). `LobbyRepository` already raised a retryable
      error and is not covered by a dedicated test.
- [ ] Unit tests for `LobbyRepository` and `SessionRepository`. Today they are
      only covered end-to-end through the Lambda tests.
- [ ] Tampered or mismatched cursors for `candidates`, `lobbies` and
      `due-deadlines`.
- [ ] Oversize session state or history chunks (> 256 KiB, expecting `Invalid`).
- [ ] Out-of-order presence generations.
- [ ] A Bot lobby that never connects blocking a Normal join until it expires (M5).
- [ ] A repeated Normal or Ranked join after pairing.

## Confirmed correct

- Conditional writes on ticket claim, cancel, expire and pair cannot both
  succeed against the same ticket.
- Retried mutations replay their stored result, and a reused request id with
  different input is rejected.
- Session commits require the expected current revision, and writes to retired
  sessions are blocked.
- Every read from an index is re-checked with a strongly consistent read before
  anything acts on it.
- Cursors are bound to their partition and cutoff.
- Timestamps are stored as fixed-width UTC strings, so string comparisons in
  conditions are valid.
- Item sizes stay under DynamoDB's 400 KB limit (256 KiB of JSON is about 341 KB
  after base64 encoding).
- Cache-type selection and URL validation in
  [MatchmakingServiceExtensions.cs](../../src/GammonX/GammonX.Server/Extensions/MatchmakingServiceExtensions.cs)
  are covered by `MatchmakingConfigurationTests`.
- LOCAL mode keeps `main`'s behavior for:
  - the ranked rating window (50/100/200/400 steps) and the ranked bot fallback;
  - normal first-in-first-out pairing, including putting tickets back after a
    failure;
  - lobby cleanup timing, including the re-check after acquiring the lease;
  - client payload field names.
