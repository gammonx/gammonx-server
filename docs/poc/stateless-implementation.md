# Stateless game server implementation plan

Matchmaking records, live match sessions and turn deadlines must survive a process restart once the durable provider is enabled. Implement each step behind the existing server entry points. The completion checks use in-memory repositories, DynamoDB Local and independent server processes. They can run before the AWS deployment decision.

### 1. Define repository contracts and capture existing behavior

- [x] Extract async interfaces for matchmaking, match session access and turn registration. Preserve detached reads, isolated working copies, explicit commit/removal and player-to-match lookup from [MatchSessionRepository](../../src/GammonX/GammonX.Server/Services/local/MatchSessionRepository.cs). Separate live connection lookup and event delivery from session mutation. Replace concrete repository and matchmaking casts in callers, including metrics.
- [x] Supply memory implementations with one shared human participation reservation across normal, ranked and bot modes. Preserve immediate bot join, status polling by either queue ID, cancellation and participant-only match lookup. A retry of the same join returns the original outcome.
- **Completion check.** Start the server with its existing configuration. Exercise join, poll, cancel, play and reconnect using the current payloads. Extend `MatchesControllerTests`, `MatchmakingServiceTests`, `RankedBotMatchmakingTests` and `MatchSessionRepositoryTests` to cover the new contracts.

### 2. Create the independent live-state table

- [x] Configure the additional table with `AWS__DYNAMODB_LIVESTATE_TABLENAME`. Either table can be provisioned independently. Configuring both requires distinct names. Ratings use `AWS__DYNAMODB_TABLENAME`. The game server uses its memory providers until the three durable repositories are ready for cutover.
- [x] Define keys for tickets, human reservations, lobbies, session revisions and per-player turn registrations. The sparse `GSI1` groups pending tickets by normalized queue, expiring lobbies by start deadline and turn registrations by next due time. Each query returns a page and a continuation key. Strong primary-key reads and conditional transactions verify candidates.
- **Completion check.** Exercise neither table, either table alone and both together. Run initialization twice and concurrently. Verify records land in the intended table and the live-state schema supports each lookup.
- **Provisioning.** Normal Lambda startup checks each configured table, creates missing tables, validates their schemas and waits for their indexes before accepting invocations. A shared repository routes reads and writes using the item factory and the configured table names.

### 3. Persist queue, participation and lobby transitions

- [ ] Atomically enqueue and reserve the human player. Pairing conditionally claims live tickets, publishes one lobby and updates tickets and reservations together. Direct bot joins reserve only the human. Record immutable participant IDs and bot settings in the lobby. Preserve ordered normal matching, ranked widening windows, human preference and the existing bot fallback.
- [ ] Bind join, poll and cancel to the caller. Renew a pending ticket only while live. Condition cancellation and the 30-second inactivity expiry on the ticket being pending. Fence cleanup by participation ID so a delayed operation cannot release a newer reservation. Retain the five-minute pre-start deadline from lobby creation.
- **Completion check.** Two workers race enqueue, pairing, cancel and expiry against the same table. Both tickets resolve to one match. Replaying a committed request after losing its response creates no second match. Cover simultaneous participation attempts across modes and shared bot reuse.

### 4. Round-trip a playable match session

- [ ] Add a versioned persistence DTO and explicit mapping in both directions for each concrete match and game variant. Inventory state used by the next command, including board, score, player claims, turn, rolled and remaining dice, move/undo state, cube, game sequence, histories and bot identity. Keep runtime services and connection handles outside the snapshot. Rehydrate through the appropriate factories without generating new IDs, rolls or timestamps.
- [ ] Bound record size. Store growing game history in keyed chunks and publish a consistent revision reference when a snapshot spans items. Specify how readers handle supported older schema versions and an unknown future version.
- **Completion check.** For backgammon, Tavla and Tavli, including Plakoto, read a committed session from a fresh repository and execute the next legal command. Compare its result with the memory implementation. Include pending undo, cube response, game transition and a long match whose history spans items.

### 5. Implement concurrent session updates and lifecycle cleanup

- [ ] Implement create, read, commit and remove in the DynamoDB match session repository. Condition commits on the expected revision and lifecycle state. Return a conflict for stale commands and re-read after an ambiguous write. Identify each logical mutation across retries, especially dice rolls, bot moves and terminal outcomes.
- [ ] Migrate hub commands, bot callbacks, reconnect reads and lobby cleanup to the repository interface. At match start, update the session and lobby state together. Preserve human reservations through play. On termination, retire the session, release only its reservations and durably record pending result publication with a stable ID. Retry publication idempotently. Emit client events after commit through the existing delivery interface.
- **Completion check.** Two repository instances race start against lobby expiry, moves against each other and removal against a stale commit. Restart between commit and publication. Verify one resulting state, one logical result and successful participant lookup after lobby removal. Cover `MatchLobbyCleanupTests` and the existing hub integration tests.

### 6. Persist turn deadlines alongside state changes

- [ ] Replace cancellation-token identity in [the turn scheduler](../../src/GammonX/GammonX.Server/Services/session/MatchLifecycleService.Deadlines.cs) with a durable registration generation. Store match ID, player ID, action, optional game ID and turn number, warning and expiry instants, warning status and next due time. Allow simultaneous obligations for different players. Use the lobby as the validity check for a pre-session join deadline.
- [ ] In the same transaction as the relevant lobby or session change, create, replace or remove the affected registrations. Mark disconnect suppression or invalidate the registration durably before acknowledging disconnect. On reconnect, follow the current re-registration rules. On completion or abandonment, invalidate every outstanding turn registration. Keep the existing time limits, bot exclusions and warning semantics.
- **Completion check.** Using the existing deadline test clock, verify each obligation, simultaneous player deadlines, replacement, cancellation, disconnect/reconnect and terminal cleanup. A fresh reader sees the committed state and matching registrations after a simulated failure. Shutting down a process preserves outstanding deadlines.

### 7. Recover and execute due turn work

- [ ] On startup and periodically, query due registrations with pagination. Re-read the current generation and obligation before acting. Use a bounded, recoverable claim for warning delivery, resolve the current recipient through the delivery interface and suppress warnings after expiry. Give retried warning events a stable identity.
- [ ] At expiry, condition one transaction on the current generation, due time, valid lobby/session revision and outstanding obligation. Apply the existing timeout action and retire or replace the registration together. Retry conflicts against current state. A failed worker leaves due work discoverable. TTL is reserved for eventual record cleanup.
- **Completion check.** Extend `TurnTimerIntegrationTests` with two workers and a controlled clock. Stop one before warning, between warning and expiry, and during timeout processing. Verify original deadlines, no forfeiture after a superseding move or disconnect, and one timeout effect when both workers wake late. Cover both a pre-session join and an active game.

### 8. Verify and rehearse provider cutover

- [ ] Run the same repository contracts with both providers and an end-to-end flow through the current HTTP and hub interfaces. Restart the server mid-match, reconnect, restore the board, complete a turn and observe a previously scheduled deadline. Verify completed results and ratings continue to use their existing table.
- [ ] Measure session sizes, commit conflicts, due-work lag and retries under representative play. Rehearse switching providers at a quiescent boundary: stop admissions, finish or expire outstanding tickets, lobbies, matches and associated work, switch all state consumers together and resume. Use the same boundary for rollback so the memory provider cannot silently strand durable matches.
- **Completion check.** Demonstrate a full match, restart recovery, concurrent deadline processing and a forward/backward provider switch without duplicate results or stranded participants. Record observed limits before enabling the durable provider for live games.
