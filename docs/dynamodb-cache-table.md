# Cache Table

This document describes the schema currently written by the distributed cache
item factories and cache repositories in
`src/GammonX/GammonX.DynamoDb/Items/cache` and
`src/GammonX/GammonX.DynamoDb/Repository/cache`. It covers matchmaking,
pre-start lobbies, live match sessions, session history pages, deadlines, and
the coordination records used by those operations.

The cache table is configured separately from the durable storage table through
`AWS__DYNAMODB_CACHE_TABLENAME` and is only used when the Lambda runs with
`AWS__CACHE_TYPE=DISTRIBUTED`; see the
[Lambda configuration](../src/GammonX/GammonX.Lambda/Readme.md#configuration).
The table has string primary keys `PK` and `SK`, and a `GSI1` index with string
keys `GSI1PK` and `GSI1SK`. The index projects all attributes and the table uses
on-demand billing. Against a local DynamoDB endpoint the Lambda initializer
creates it with this schema; in AWS the infrastructure provisions it.

## Single Table Design

| PK | SK | ItemType | Purpose |
| --- | --- | --- | --- |
| `MATCH#<MatchId:N>` | `SESSION` | `MatchSessionHead` | Current revision and retirement fence |
| `MATCH#<MatchId:N>` | `REV#<Revision:D19>` | `MatchSessionRevision` | Immutable session snapshot |
| `MATCH#<MatchId:N>` | `PAGE#<Hash>` | `SnapshotPage` | Content-addressed game history chunk |
| `MATCH#<MatchId:N>` | `LOBBY` | `MatchLobby` | Match waiting to start |
| `MATCH#<MatchId:N>` | `TURN#<PlayerId:N>` | `TurnRegistration` | Player deadline and warning |
| `MATCH#<MatchId:N>` | `TURN_PRESENCE` | — | Connection generations and concurrency stamp |
| `MATCH#<MatchId:N>` | `MUTATION#<RequestId:N>` | — | Session mutation idempotency receipt |
| `TICKET#<TicketId:N>` | `TICKET` | `QueueTicket` | Matchmaking ticket |
| `PLAYER#<PlayerId:N>` | `PARTICIPATION` | `PlayerParticipation` | Player's current ticket or match reservation |
| `SESSIONPLAYER#<PlayerId:N>` | `<MatchId:N>` | — | Reverse index from player to session |
| `SESSIONS` | `COUNT#<Shard:D2>` | — | Session count shard (16 shards) |
| `REQUEST#<RequestId:N>` | `RECEIPT` | `LobbyReceipt` | Matchmaking command idempotency receipt |
| `SESSION_RESULTS#<Shard:D2>` | `<RequestId:N>` | — | Pending completed-game or match publication (16 shards) |
| `ANALYSIS#<MatchId:N>` | `VERSION#<Sha256Hex>` | `MatchAnalysis` | Cached match or game analysis of one analysis version |

`<MatchId:N>`, `<TicketId:N>`, `<PlayerId:N>`, and `<RequestId:N>` are compact
32-character GUIDs without hyphens. GUID attributes stored on the items use
hyphenated `D` format. `<Revision:D19>` is a decimal revision padded to 19
digits so sort-key order follows numeric revision order.

Records with `ItemType` are written through the cache item factories, except
the match analysis, which `AnalysisCacheRepository` writes directly. The
key-only indexes, aggregate count, presence snapshot, mutation receipts, and
publication records are written directly by repository operations and do not
have an `ItemType`.

## Attribute Formats

- `PK`, `SK`, `GSI1PK`, and `GSI1SK` are DynamoDB strings.
- IDs stored as item attributes are GUID strings in `D` format. Key templates
  use compact GUIDs (`N`) where shown above.
- Queue ticket and lobby enum attributes (`Variant`, `Mode`, `Type`, and
  `RequestedBotLevel` or `BotLevel`) are DynamoDB numbers containing the enum's
  integer value. Queue index partitions use those same integer values.
- `CurrentRevision`, `Revision`, `TurnNumber`, and numeric matchmaking values
  are DynamoDB numbers. Nullable attributes are omitted when not set.
- Timestamps are UTC strings in
  `yyyy-MM-dd'T'HH:mm:ss.fffffffZ` format. Time-ordered index keys use
  `DateTimeOffset.UtcTicks` as a zero-padded 19-digit number.
- Session revision snapshots and snapshot pages store their serialized JSON as
  base64 strings. Lobby receipt results are stored as JSON strings.
  Receipt fingerprints are SHA-256 hex strings.
- `Ttl` is a number in Unix epoch seconds; see [Expiration](#expiration).

## Matchmaking

### Queue Ticket

Pending tickets are indexed by queue and enqueue time. Once a ticket is matched,
its `MatchId` is set and its `GSI1PK` / `GSI1SK` attributes are omitted, so it
no longer appears in candidate queries. The queue partition uses numeric enum
values; for example, Backgammon (`0`), Ranked (`1`), SevenPointGame (`1`) gives
`QUEUE#0#1#1`.

```json
{
  "PK": "TICKET#{TicketId:N}",
  "SK": "TICKET",
  "GSI1PK": "QUEUE#0#1#1",
  "GSI1SK": "{EnqueuedAtUtcTicks:D19}#{TicketId:N}",
  "ItemType": "QueueTicket",
  "TicketId": "{guid}",
  "PlayerId": "{guid}",
  "Variant": 0,
  "Mode": 1,
  "Type": 1,
  "EnqueuedAt": "2026-01-01T12:00:00.0000000Z",
  "LastSeenAt": "2026-01-01T12:00:00.0000000Z",
  "Rating": 1500.0,
  "RequestedBotLevel": 99
}
```

`LastPollAt` is written when present. `MatchId` is written only after pairing.
Bot tickets are paired immediately and are not listed in the human candidate
queue index.

### Lobby

A lobby is stored in the match partition and indexed by expiry time. Human
matchmaking lobbies have two player IDs; a bot lobby records the bot difficulty
and its stable bot player ID as `SecondPlayerId`.

```json
{
  "PK": "MATCH#{MatchId:N}",
  "SK": "LOBBY",
  "GSI1PK": "LOBBY_EXPIRY#{Shard:D2}",
  "GSI1SK": "{ExpiresAtUtcTicks:D19}#{MatchId:N}",
  "ItemType": "MatchLobby",
  "MatchId": "{guid}",
  "FirstPlayerId": "{guid}",
  "SecondPlayerId": "{guid}",
  "Variant": 0,
  "Mode": 1,
  "Type": 1,
  "BotLevel": 99,
  "ExpiresAt": "2026-01-01T12:10:00.0000000Z"
}
```

### Player Participation

This reservation prevents a player from holding multiple tickets or matches at
once, across queue modes. `MatchId` is absent while the ticket is pending and
present after pairing.

```text
PK=PLAYER#{PlayerId:N}
SK=PARTICIPATION
ItemType=PlayerParticipation
Attributes: PlayerId (D GUID), TicketId (D GUID), optional MatchId (D GUID)
```

### Lobby Receipt

Mutations that stage writes store their serialized result and a fingerprint
binding the request ID to the operation, actor, and arguments in the same
transaction. Retrying the same request replays the original result; reusing the
ID for different input conflicts.

```json
{
  "PK": "REQUEST#{RequestId:N}",
  "SK": "RECEIPT",
  "ItemType": "LobbyReceipt",
  "Id": "{guid}",
  "Fingerprint": "{SHA-256 hex}",
  "Result": "{serialized DistLobbyResult JSON}"
}
```

## Match Sessions

### Session Head and Revisions

The `SESSION` item is the mutable head; each committed state is written as an
immutable revision. A read at revision zero resolves the current head, while a
nonzero revision addresses a snapshot directly. A negative `CurrentRevision`
marks a retired session; its absolute value is the logical revision.

```json
{
  "PK": "MATCH#{MatchId:N}",
  "SK": "SESSION",
  "ItemType": "MatchSessionHead",
  "MatchId": "{guid}",
  "CurrentRevision": 5
}
```

```json
{
  "PK": "MATCH#{MatchId:N}",
  "SK": "REV#0000000000000000005",
  "ItemType": "MatchSessionRevision",
  "MatchId": "{guid}",
  "Revision": 5,
  "Snapshot": "{base64-encoded UTF-8 session JSON}"
}
```

### Snapshot Pages

Large game histories are stored separately as immutable, content-addressed
pages. The uppercase SHA-256 hash is part of the sort key and includes the
serialized chunk, including its `Next` reference. The session snapshot refers
to the head page; each page can link to the next page. `write-history` stores a
page only while the match has a live session head, or a lobby whose first
session commit is still pending. Otherwise it returns a conflict, which the game
server handles like a lost commit race.

```json
{
  "PK": "MATCH#{MatchId:N}",
  "SK": "PAGE#{Sha256Hash}",
  "ItemType": "SnapshotPage",
  "MatchId": "{guid}",
  "Hash": "{uppercase SHA-256 hex}",
  "Next": "{next SHA-256 hex, when present}",
  "Data": "{base64-encoded serialized GameHistoryChunk}"
}
```

### Session Mutation Receipt

Session mutation receipts share the match partition with the session data. They
are conditionally inserted in the same transaction as the mutation, and retain
the fingerprint and committed logical revision.

```text
PK=MATCH#{MatchId:N}
SK=MUTATION#{RequestId:N}
ItemType is not stored
Attributes: Fingerprint (SHA-256 hex), Revision (number)
```

## Turn Deadlines and Presence

Each player registration tracks the outstanding action, warning time,
expiration, and a generation used to reject stale scheduled work. Its
due-index sort key initially uses `WarnAt`, moves to `WarningClaimUntil` while
a worker holds the warning, and moves to `ExpiresAt` after acknowledgment.
When a worker claims an expired registration, the key moves to `ExpiryClaimUntil`
so the registration becomes discoverable again if that worker stops. Releasing an
unresolved claim moves the key back to the expiry.

```json
{
  "PK": "MATCH#{MatchId:N}",
  "SK": "TURN#{PlayerId:N}",
  "GSI1PK": "TURN_DUE#{Shard:D2}",
  "GSI1SK": "{WarnAtUtcTicks:D19}#{MatchId:N}#{PlayerId:N}",
  "ItemType": "TurnRegistration",
  "MatchId": "{guid}",
  "PlayerId": "{guid}",
  "Generation": "{guid}",
  "Action": "PlayTurn",
  "WarnAt": "2026-01-01T12:00:30.0000000Z",
  "ExpiresAt": "2026-01-01T12:01:00.0000000Z",
  "WarningSent": false,
  "GameId": "{guid}",
  "TurnNumber": 12
}
```

While any human participant is disconnected, the other players' turn
registrations are paused (deleted). The disconnected player instead gets a
registration with `Action = "Reconnect"`. Its `ExpiresAt` is the disconnect
time plus the remaining grace period sent with the presence change (at most
`TurnDeadlineRules.DisconnectGrace`, 30 seconds). `WarnAt` equals `ExpiresAt`
and `WarningSent` is `true`, so it is indexed at its expiry and never warned.
Later commits keep this registration unchanged; a reconnect before expiry
replaces it with the player's normal obligation.

The `TURN_PRESENCE` item stores a `Stamp` and serialized `Connections` map.
Each connection records a generation and connected state. Deadline writers
compare the observed stamp in their transaction, fencing concurrent presence
changes, including when the item was absent at read time.

| Session API operation | Behavior |
| --- | --- |
| `read-deadlines` | Read the current registrations for one match. |
| `update-presence` | Update a connection generation and reconcile the match's registrations. Generations must be version 7 GUIDs. A connect is rejected if its generation's timestamp is older than the recorded one. A pre-session update also checks that the lobby exists. A disconnect may carry `gracePeriod`; a reconnect is rejected once the player's `Reconnect` registration has expired. |
| `due-deadlines` | Page through work due by Lambda UTC time. An optional `dueThrough` can request an earlier cutoff. Continue with the returned `cursor` and `asOf` cutoff. |
| `claim-expiry` | Conditionally claim the current, expired generation using `deadline.expiryClaimId`. The owner can renew the claim on a revision conflict. Another worker can take over after 30 seconds. When both players are absent, one registration becomes eligible once both grace periods expire. |
| `release-expiry` | Remove `ExpiryClaimId` and `ExpiryClaimUntil` if the registration generation and `deadline.expiryClaimId` still match. A worker releases a claim it could not resolve, making the expiry due for the next scan. |
| `claim-warning` | Check the registration generation, current recipient, lobby or session revision, and owed action. Set `WarningClaimId` and hold the warning for up to five seconds, capped by `ExpiresAt`. |
| `record-warning` | Acknowledge delivery against the registration generation and claim ID. Clear `WarningClaimUntil` and index the registration at expiry. |

The due index provides candidates and may briefly show old entries. Lambda
reads current items and checks the claim or expiry against its own clock.
An expiry mutation uses `commit` or `remove` with the player, registration generation,
and `expiryClaimId` from the successful claim. Lambda
validates the outstanding action against the current lobby or session and
conditions the same transaction on the expected revision, presence stamp,
registration generation, expiry, and the current `ExpiryClaimId`. The transaction consumes or replaces the
registration along with the timeout effect. A `Reconnect` expiry is accepted
only while the player is still disconnected, and only as one of three
outcomes: abandoning an unstarted lobby or session (`remove` with
`unstartedOnly`), a terminal `commit` (the absent player resigned), or a
`remove` of a started match without a result when both human players are
disconnected and both `Reconnect` registrations have expired. Removing a lobby or retiring a
session deletes its deadlines and presence row. See the [connection guide](disconnect.md)
for timer policy and reconnect behavior.

## Counters and Publications

The active session count is spread over 16 shard items. A session's creating
and retiring transactions update its shard's `Total` atomically, and the shard
is derived from the match ID, so both land on the same item. Concurrent session
transactions therefore only contend when they hit the same shard. The `count`
operation sums all shards with one strongly consistent query.

```text
PK=SESSIONS
SK=COUNT#{Shard:D2}   (00 to 15; first 4 bytes of the match ID, modulo 16)
ItemType is not stored
Attributes: Total (number)
```

A session mutation retries a cancelled transaction from fresh reads up to eight
times. If it still fails only because of `TransactionConflict` (lost write
races, no failed condition), the request is answered with HTTP 503 instead of
a conflict, and the game server retries it with the same request ID. A failed
condition still returns a conflict or replays the earlier result.

Completed game rounds and terminal matches create publication records in the
same transaction as the session revision. They are spread over 16 shards by
request ID (see [Sharded due-work partitions](#sharded-due-work-partitions)).
Every game server pages through all shards every five seconds. Before it
publishes a result, a server claims it with `claim-result`, so only one server
publishes the result at a time. The claim sets `ClaimedUntil` one minute ahead
and increments `Attempts`. A failed attempt keeps its claim until it lapses,
which spaces retries one minute apart. A server that stops during an attempt is
replaced once the claim lapses.

The server acknowledges a result with `acknowledge-result`, which deletes its
item after the game, match, statistics, and rating work has been sent. There is
no dead-letter queue. If the tenth attempt fails, the server logs an error with
the match ID, result ID, revision, game round, and match-ended flag, and then
deletes the result. These values identify the immutable revision from which the
records can be rebuilt. A slow attempt can outlast its claim, so records can be
sent more than once. The historical, statistics, and rating handlers drop
duplicates.

```text
PK=SESSION_RESULTS#{Shard:D2}   (shard of the request ID)
SK={RequestId:N}
ItemType is not stored
Publication={serialized TerminalSessionResult JSON}
ClaimedUntil={UTC instant}      (set by the first claim)
Attempts={number}               (set by the first claim)
```

## Match Analyses

The DISTRIBUTED game server caches match and individual game analyses through
`POST /analysis/{get|put|claim|release}` (`AnalysisCommands`, Lambda `AnalysisHandler`); see
[match-analysis.md](match-analysis.md#analysis-api-game-server). An entry
holds the analysis of both players for one analysis version.

```text
PK=ANALYSIS#{MatchId:N}
SK=VERSION#{SHA-256 hex of the version key}
ItemType=MatchAnalysis
Data={GZip-compressed analysis JSON}   (Binary, at most 350 KB)
Ttl={epoch seconds}
```

- A put replaces the entry; a get of an expired entry answers `Missing`.
- The version key is the analysis version for a match and
  `game:{GameId:N}:{analysis version}` for a single game. The version names
  every game modus and its net. Hashing it keeps the sort key a fixed length,
  and a net promotion produces a new key.
- The `event-summary` key contains a five-minute match-end view shared
  by the two participants. Its payload carries the analysis version and
  contains no decisions. Full game and match entries remain separate.
- The analyses have their own partition, so the session queries on
  `MATCH#` never read them.

### Game analysis claims

Before calling Mars on a miss, the worker or match request claims the
game with a unique owner ID. The claim uses the analysis partition and
the hash of `claim:game:{GameId:N}:{analysis version}`. It contains
`ClaimOwner` and `Ttl`. A conditional put accepts only a missing or
expired claim or a repeat from its owner. A competing request receives
409 and checks for the result with backoff. Result reads are strongly
consistent, including a second check after acquiring the claim.
A conditional delete releases only the caller's own claim.

Claims last `BOT_SERVICE__ANALYSIS_TIMEOUT_SECONDS` plus 30 seconds
(150 seconds by default). An owner stops work five seconds before expiry.
A waiter can reclaim abandoned work after expiry. Waiting for another
owner is bounded to the lease duration plus five seconds, after which
the request can be retried.

## Global Secondary Index

The table has one global secondary index named `GSI1`:

| Index | Partition key | Sort key | Projection |
| --- | --- | --- | --- |
| `GSI1` | `GSI1PK` | `GSI1SK` | `ALL` |

The index supports three access patterns:

- **Queue candidates:** `GSI1PK = QUEUE#<VariantInt>#<ModeInt>#<TypeInt>`.
  `GSI1SK` is `{EnqueuedAtUtcTicks:D19}#{TicketId:N}`. Only pending human
  tickets have these attributes.
- **Expiring lobbies:** `GSI1PK = LOBBY_EXPIRY#<Shard:D2>`.
  `GSI1SK` is `{ExpiresAtUtcTicks:D19}#{MatchId:N}`.
- **Due turn deadlines:** `GSI1PK = TURN_DUE#<Shard:D2>`.
  `GSI1SK` is `{NextDueUtcTicks:D19}#{MatchId:N}#{PlayerId:N}`.

All time-index values use fixed-width decimal ticks so DynamoDB string ordering
matches chronological ordering. To include every item at a cutoff tick, queries
use the inclusive upper bound `{CutoffUtcTicks:D19}#~`.

### Sharded Due-Work Partitions

Every turn commit rewrites a `TURN#` row's index key, and every lobby and
pending result is written by matchmaking or session transactions. A single
index or base-table partition for this work would cap its write rate, and a
throttled index partition also slows writes to the base table. The
`LOBBY_EXPIRY`, `TURN_DUE`, and `SESSION_RESULTS` partitions are therefore
spread over 16 shards each:

- The shard is the first 4 bytes of the match ID (lobbies, turn registrations)
  or request ID (pending results), read little-endian, modulo 16, written as
  two digits (`00` to `15`). An item keeps its shard when it is rewritten.
- A page reads the shards in ascending order and continues in the next shard
  until it holds 32 items, so a page is ordered within each shard but not
  across shards. The workers process every due item up to the cutoff and do
  not depend on a global order.
- A page cursor identifies the last returned item. Its match or request ID
  selects the shard to resume in, so the cursor formats are unchanged.

Queue candidate partitions are not sharded, because matchmaking reads each
queue in FIFO order.

## Example Requests

### Read a Player's Participation

- Get `PK = PLAYER#<PlayerId:N>` and `SK = PARTICIPATION`.

### List Matchmaking Candidates

- For each queue of the requested mode, ordered by variant and then type,
  query `GSI1` with `GSI1PK = QUEUE#<VariantInt>#<ModeInt>#<TypeInt>`,
  ordered by `GSI1SK`. For example, the ranked Backgammon seven-point queue is
  `QUEUE#0#1#1`.
- A page continues in the next queue until it holds 32 tickets. The cursor
  names the queue and index position of the last ticket, and the next page
  starts after it.

### Find Lobbies Expiring by a Cutoff

- Query `GSI1` with `GSI1PK = LOBBY_EXPIRY#<Shard:D2>` and
  `GSI1SK <= <CutoffUtcTicks:D19>#~` for each of the 16 shards.

### Read Registrations for a Match

- Query the base table with `PK = MATCH#<MatchId:N>` and the `TURN#` sort-key
  prefix using a strongly consistent read.

### Find Due Warnings or Expirations

- Query `GSI1` with `GSI1PK = TURN_DUE#<Shard:D2>` and
  `GSI1SK <= <NowUtcTicks:D19>#~` for each of the 16 shards.
- Continue from `LastEvaluatedKey` within a shard, then with the next shard. An abandoned warning
  claim becomes due again at the claim end, or becomes eligible for timeout
  processing if the turn has expired. An abandoned expiry claim becomes due
  again at `ExpiryClaimUntil`; a released one is due again immediately.

### Read the Current Session

- Get `PK = MATCH#<MatchId:N>` and `SK = SESSION`.
- Read the referenced `REV#<Revision:D19>` item for the immutable snapshot.
- Read `PAGE#<Hash>` items as needed to follow a history chain.

### Read a Player's Sessions

- Query the table with `PK = SESSIONPLAYER#<PlayerId:N>`.
- Each item has `SK = <MatchId:N>` and contains only its key attributes.

### Read Pending Result Publications

- Query `PK = SESSION_RESULTS#<Shard:D2>` for each of the 16 shards. The
  result cursor is the last returned request ID; its shard and key are the
  exclusive start for the next page.
- Update the publication key, conditioned on the item existing and on
  `ClaimedUntil` being absent or not after now. The update sets a new
  `ClaimedUntil` and adds one to `Attempts`.
- Delete the publication key to acknowledge completed processing or to drop a
  result after its last attempt.

## Expiration

Repository conditions enforce ticket inactivity, lobby expiry, and turn
timeouts; those items, turn registrations, presence rows, player indexes, and
pending publications are deleted explicitly. Items without an explicit delete
path carry a DynamoDB TTL attribute instead:

| Item | Retention after the last write |
| --- | --- |
| Lobby receipt (`REQUEST#…`) | 1 day |
| Session mutation receipt (`MUTATION#…`) | 1 day |
| Session head (`SESSION`), including a retired head | 7 days |
| Session revision (`REV#…`) | 7 days |
| Snapshot page (`PAGE#…`) | 7 days |
| Match analysis (`ANALYSIS#…`) | 1 day |

- `Ttl` is a DynamoDB number holding the expiry in Unix epoch seconds.
- Against a local DynamoDB endpoint, the Lambda initializer enables TTL on
  `Ttl` for the cache table only, never for the storage table. Startup fails if
  the cache table already expires items by another attribute. In AWS the
  infrastructure must enable TTL on `Ttl`.
- A live session rewrites its head and adds a revision on every commit, and
  turn deadlines keep commits minutes apart, so a live session's items never
  approach their expiry. Superseded revisions, orphaned pages, and receipts
  expire on their own.
- DynamoDB deletes expired items in the background, typically within a few
  days of expiry. Repository logic never relies on an expired item being gone.
- The game server skips writing a page whose address it already read or wrote
  in the same lease, so finished games are not rewritten on every commit.
