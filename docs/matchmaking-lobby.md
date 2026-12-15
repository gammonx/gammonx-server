# Matchmaking and Lobby Lifecycle

This document follows a player from queue admission through lobby creation and
the handoff to the SignalR match hub. It describes both matchmaking providers:
`LOCAL`, which is the default, and `DISTRIBUTED`, selected with
`GAME_SERVICE__CACHE_TYPE=DISTRIBUTED`.

The distributed provider stores tickets, player reservations, and pre-start
lobbies in the DynamoDB cache table through the Lambda API. Ratings still come
from the existing storage repository. Selecting distributed matchmaking does
not make SignalR connections or group delivery distributed; see the
[connection and disconnect guide](./disconnect.md), the
[cache-table schema](./dynamodb-cache-table.md), and the
[stateless implementation notes](./poc/stateless-implementation.md).

`DISTRIBUTED` requires `REPOSITORY__BASEURL` to point at the API Gateway stage
that serves the `lobby` and `session` routes. That Lambda only serves them with
`AWS__CACHE_TYPE=DISTRIBUTED`; see the
[Lambda configuration](../src/GammonX/GammonX.Lambda/Readme.md#configuration).
Startup rejects the URL unless it
uses HTTPS. Plain HTTP is accepted only on a loopback host or when the host
environment is `Development`. The local Docker Compose setup depends on that
`Development` exception to reach LocalStack at
`http://aws-stack-local:4566/restapis/gammonx/dev/_user_request_/`, because
[`scripts/stack-init.sh`](../scripts/stack-init.sh) pins the REST API ID to
`gammonx`.

### Cache API access

The `lobby` and `session` routes change shared match state and trust the
`X-GammonX-Player` header as the verified player. They must only accept calls
from the game service, so API Gateway authorizes them with IAM (`AWS_IAM`). The
game service checks the player against the authenticated caller before it sets
that header; it never forwards the client's token.

- `REPOSITORY__REGION` turns on SigV4 signing of every cache request for the
  `execute-api` service in that region. The signature also covers
  `X-GammonX-Player`.
- Credentials come from the AWS SDK default chain: environment variables
  locally and the task role on ECS. That identity needs `execute-api:Invoke` on
  `POST /lobby/*` and `POST /session/*` of the stage.
- Outside the `Development` environment, `DISTRIBUTED` refuses to start without
  `REPOSITORY__REGION`, unless the gateway is on a loopback host.
- Docker Compose sets `REPOSITORY__REGION=us-east-1` and dummy `local`
  credentials, and `stack-init.sh` creates both routes with `AWS_IAM`.

### Cache request timeouts and retries

Every cache request is safe to repeat: mutations carry a request ID that Lambda
deduplicates, and reads have no effect. The game service therefore retries a
request after a timeout, a transport or payload error, throttling (429), or a
server error (5xx). Rejected input (400) and domain outcomes such as a conflict
are not retried.

| Setting | Default | Meaning |
| --- | --- | --- |
| `GAME_SERVICE__CACHE_TIMEOUT_SECONDS` | `5` | Timeout of a single attempt. |
| `GAME_SERVICE__CACHE_MAX_RETRY_ATTEMPTS` | `3` | Total attempts, including the first one. |
| `GAME_SERVICE__CACHE_RETRY_BASE_DELAY_MILLISECONDS` | `100` | Delay before the second attempt; it doubles for each further attempt. |

With the defaults, a request that never gets an answer fails after about
15.3 seconds. Startup rejects a timeout or attempt count below 1 and a negative
delay. Docker Compose raises the timeout to 10 seconds because LocalStack Lambda
cold starts can take several seconds.

### Idle background workers

In `DISTRIBUTED` mode the polling background workers call the cache API even
when nobody plays: the [matchmaking workers](#3-match-queued-players), the
[turn deadline worker](disconnect.md#distributed), and the result publication
worker. To avoid that cost, each game server parks these workers after a period
without activity and wakes them on the next activity.

| Setting | Default | Meaning |
| --- | --- | --- |
| `GAME_SERVICE__WORKER_IDLE_TIMEOUT_SECONDS` | `600` | Time without activity after which the workers stop polling. |

- Activity is any SignalR connect, disconnect, or hub method call, and any
  authorized controller request such as a join, poll, or cancel. Health checks
  do not count, so load balancer probes cannot keep the workers awake. An open
  but silent SignalR connection does not count either.
- Pending work that a worker finds also counts: due turn deadlines, pending
  match results, queued tickets, and expired lobbies. The workers keep running
  until that work is drained.
- Server startup counts as activity, so work left in the cache by a previous
  process, such as turn deadlines of players who were connected to it, is
  handled after a restart or deployment.
- A parked worker resumes as soon as activity is signaled. A join therefore
  starts matchmaking without an extra delay.
- Startup rejects a timeout below 330 seconds: the longest turn deadline (300
  seconds in bot matches) plus the 30-second disconnect grace period. Every
  deadline registered during the last activity therefore expires while the
  workers still run.
- Work that keeps failing until the workers park stays in the cache and is
  processed as overdue on the next activity. For example, a match result that is
  still within its retry budget is then published late.
- `LOCAL` mode never parks its workers, because they only read process memory.

## State Ownership

| State or behavior | `LOCAL` | `DISTRIBUTED` |
| --- | --- | --- |
| Pending tickets and player reservations | Process memory, shared by the local matchmaking modes | DynamoDB cache table, accessed through Lambda |
| Published pre-start lobbies | Process memory | DynamoDB cache table |
| Player ratings for ranked admission | Existing ratings repository | Same ratings repository |
| Matchmaking and expiry workers | Hosted by each game-server process | Same workers; each process calls the shared cache API |
| Current SignalR connection IDs and groups | Process-local | Still process-local |

`DISTRIBUTED` makes admissions and lobby transitions visible to other game
servers and protects competing transitions with conditional transactions.
`LOCAL` coordinates concurrent calls within one process only. Neither provider
shares SignalR socket IDs or group messages between game-server processes.

## End-to-End Flow

### 1. Join a queue

The client posts a `JoinRequest` to `POST /api/matches/join` with its player ID,
match variant, matchmaking mode, match type, and optional bot level. The
controller checks that the requested player matches the authenticated caller
when an identity is present, then selects the service for that mode.

The queue is identified by variant, mode, and match type. Bot difficulty is
only part of the key for a direct bot game: normal and ranked player queues
normalize it to `Unknown`.

- **Normal:** admit a player to a human queue. Client-selected bot difficulty
  does not split that queue.
- **Ranked:** read the player's rating from the ratings repository and store
  the rating on the ticket. A player without a rating uses the default rating
  of 1200.
- **Bot:** require a valid bot difficulty. Create the lobby immediately; no
  matching worker is needed for a direct bot join. The response still carries
  the ticket's queue ID with `WaitingForOpponent`; the first
  [poll](#2-poll-or-cancel) returns the match ID.

Each player may have only one pending ticket or match reservation at a time,
across all modes. Pairing changes the reservation from the ticket to the match;
the match reservation remains through play until match cleanup releases it.
Every join response carries the ticket's queue ID with `WaitingForOpponent`
and never a match ID; clients learn the match by polling. Joining the same
queue again returns the existing admission's queue ID, also after pairing.
Trying to join a different queue while reserved is rejected. To switch before the match starts,
the client [cancels](#2-poll-or-cancel) first: its queue ID while the ticket is
pending, the match ID once it has been paired.

In distributed mode, a ranked admission first tries to resume an existing
ticket for that queue. The subsequent join operation also checks the player
reservation, so concurrent joins cannot create two active tickets. The
Lambda-side repository records mutation receipts and commits ticket plus
reservation changes atomically.

### 2. Poll or cancel

While waiting, the client polls `POST /api/matches/queues/{queueId}` with its
player ID and mode. Status and cancel only accept the ticket owner's player ID:
an authenticated caller whose ID differs gets `403`, and an ID that does not own
the ticket gets `QUEUE_ERROR`. A successful poll renews the pending ticket's activity
time. If the ticket has been paired, status instead returns the assigned match
ID and `OpponentFound`.

The client may cancel through
`POST /api/matches/queues/{queueId}/cancel`, using its ticket ID or, after
pairing, the match ID:

- A still pending ticket is removed and its reservation released.
- A queue ID whose ticket pairing has already claimed is rejected with
  `QUEUE_ERROR`, and the lobby is kept. Clients cancel their queue ID when they
  leave the matchmaking view, also right after a poll returned the match; that
  cancel must not abandon the lobby the client is about to connect to.
- A match ID whose match has not started abandons the pre-start lobby for both
  players, as in [lobby expiry](#5-expire-an-abandoned-lobby): both human
  reservations are released and connected participants receive
  `ForceDisconnectEvent`. This lets a player who never connects queue again at
  once instead of waiting for the five-minute start deadline.
- A cancelled pending ticket and an abandoned lobby return `OK` with status
  `Discarded`. Once the match has started, cancelling its match ID is rejected
  with `QUEUE_ERROR`; the player resigns through the match hub instead.

Both providers treat a pending ticket as inactive after 30 seconds without a
successful poll. An inactive ticket no longer exists for status or cancel, which
both return `QUEUE_ERROR`, and the next matchmaking pass removes it. Polling does not renew a matched ticket or extend a lobby's
start deadline.

### 3. Match queued players

Normal, ranked, and bot matchmaking workers are hosted by the game server.
Each worker repeats the following pass about every two seconds:

1. Expire pending tickets that have exceeded the 30-second inactivity period.
2. Run cleanup for pre-start lobbies whose fixed five-minute start deadline
   has elapsed. One cleanup pass has a time budget of 1 second in local mode
   and of `GAME_SERVICE__CACHE_TIMEOUT_SECONDS` in distributed mode, where
   every cleanup step is a cache request. Lobbies not cleaned up within the
   budget are retried on the next pass.
3. Match eligible tickets in its mode.

Bot-mode admission is immediate, so its worker has no queue-pairing work. In
distributed mode, the normal-mode service pages the shared lobby-expiry index;
the other mode services do not repeat that scan.

In distributed mode, steps 1 and 3 share one read. A single `candidates`
request returns the pending tickets of every queue of the worker's mode, so an
idle pass costs one Lambda call per mode plus the lobby-expiry scan. The worker
asks Lambda to expire the inactive tickets it read and pairs the rest. Every
game server runs its own workers, so the request rate still grows with the
number of servers. Without activity the workers stop polling; see
[Idle background workers](#idle-background-workers).

**Normal matching** pairs live tickets from the same variant/type queue in
enqueue order. The worker claims two tickets and publishes one lobby.

**Ranked matching** first looks for another live player in the same
variant/type queue. The allowed rating difference widens with the wait of the
later-enqueued ticket: 50 points for under 5 seconds, 100 under 15 seconds,
200 under 30 seconds, and 400 thereafter. If no eligible human is found in
that pass, the ticket stays queued until it has waited at least 5 seconds
(`LobbyRules.RankedBotGrace`, currently hardcoded), so a human opponent still has
a chance to join. After that grace period, the first pass without an eligible human selects a bot
difficulty using the player's rating and the available bot ratings. With the
two-second worker interval, the bot fallback happens roughly 5 to 7 seconds
after admission.

In local mode, pairing and reservation updates run under a shared
participation lock. A lobby is published before its pending tickets are
removed; if publication fails, tickets still pending are returned to their
queues.

In distributed mode, the worker pages through the candidate tickets of its
mode from the Lambda API, queue by queue and each queue in enqueue order. The `Pair` operation rechecks ticket activity and queue/rating
eligibility, then atomically claims the tickets, updates player reservations,
and creates the lobby. If another worker or a client changed a candidate
first, the conditional transaction prevents duplicate pairing and the next
pass rediscovers current candidates. Lambda evaluates ranked eligibility with
its own clock, so it can reject a pair at a rating-window boundary as invalid
input (400). The worker then stops pairing that queue for the pass and
continues with the remaining queues.

### 4. Join the published lobby

Pairing assigns a match ID. Every client learns it by polling its ticket; for
a direct bot admission the first poll already returns it. For a human match, both
participants connect to the SignalR match hub and invoke `JoinMatchCommand`.

The hub verifies that the caller is a participant in the lobby and that an
opponent has been found. The first human to join commits a session with one
claimed seat and waits in the lobby. When the second human joins, the hub
commits the second seat, sends
`MatchLobbyFoundEvent` and `MatchWaitingForStartEvent`, and starts the
pre-start timers. In a bot match, the human invokes `JoinMatchCommand` and the
hub adds the bot as the second session participant. In distributed mode, the
session commit reconciles the durable deadlines. See the
[connection guide](disconnect.md#turn-timer-policy) for timing rules.

Each player invokes `StartMatch` to roll one opening die. On a tie, the hub
clears both dice and sends `MatchWaitingForStartEvent` with both
`StartDiceRoll` values set to `null`. Both players can re-roll immediately.
The first re-roll waits for the other player. Once the dice differ, the higher
roller starts the first game using that pair of dice.

### 5. Expire an abandoned lobby

A lobby's five-minute deadline starts when it is created and is not extended by
polling or connecting. The cleanup service acquires the match-state lease and
rechecks the lobby before removing it. If play has not started, cleanup
abandons the lobby, releases its human reservations, cancels its timers, and
sends `ForceDisconnectEvent` to connections in the match group. If the match
has started, normal lobby expiry must not remove the live session.

Local cleanup removes lobby/session state and reservations from memory.
Distributed cleanup retires the lobby, releases reservations, and removes its
durable deadlines in one transaction. The transaction checks the session
revision to preserve a concurrently started match.

### Analysis links after play

Once a game has concluded, its result is final. Between rounds the allowed
commands are `StartGame` and `ResignMatch`. A repeated `ResignGame` is rejected.

End events without a concluded game omit the analysis link.
The `game-ended` event carries `analysisUrl` for the completed game's summary.
The `match-ended` event carries `analysisUrl` for the match summary, including
the final game's aggregates. The server sends each player their own link in
`EventMatchStatePayload`. Ranked match-end events also carry `ratingUrl` for
independent rating polling. See the [analysis polling contract](match-analysis.md#after-a-game-or-match-ends).

## Local and Distributed Differences

### `LOCAL`

- The queue dictionaries, lobby lookup, and shared player-participation
  registry are in memory. All local matchmaking modes use the same
  participation registry, so a player cannot concurrently join another mode
  in the same server process.
- The workers coordinate only with the memory provider in their own process.
  Running multiple game servers with `LOCAL` creates independent queues and
  reservations.
- A process restart loses pending tickets, lobbies, and their reservations.

### `DISTRIBUTED`

- `DistMatchmakingService` calls `LobbyClient`, which posts matchmaking
  commands to the Lambda lobby API. Lambda validates player-bound operations,
  and `LobbyRepository` performs reads and conditional writes against the
  cache table.
- A player-participation record serializes that player's ticket or lobby
  reservation across queue modes and game-server processes.
- Mutations use request IDs and receipts so a retried command can return its
  committed result. Pairing rechecks ticket activity, mode, and ranked
  eligibility inside the transaction rather than trusting a worker's
  candidate page.
- Candidate and expired-lobby queries are paginated. Continuation cursors are
  bound to their original queue or deadline query.
- Multiple processes may run matchmaking workers against the same table.
  Conditional transactions ensure that concurrent workers cannot successfully
  claim the same ticket twice.
- Matchmaking state survives a game-server restart, but SignalR groups and
  connection IDs remain process-local. Cross-process event delivery requires
  SignalR scale-out configuration separately from the cache provider.

## Relevant Code

- [MatchesController](../src/GammonX/GammonX.Server/Controllers/MatchesController.cs)
  exposes join, status, and cancel.
- [MatchmakingServiceExtensions](../src/GammonX/GammonX.Server/Extensions/MatchmakingServiceExtensions.cs)
  selects and registers the provider.
- [MatchmakingWorker](../src/GammonX/GammonX.Server/Services/matchmaking/MatchmakingWorker.cs)
  runs expiry, lobby cleanup, and matching passes.
- [LocalMatchParticipation](../src/GammonX/GammonX.Server/Services/local/LocalMatchParticipation.cs)
  coordinates local player reservations.
- [DistMatchmakingService](../src/GammonX/GammonX.Server/Services/distributed/DistMatchmakingService.cs)
  implements distributed matchmaking operations.
- [LobbyRepository](../src/GammonX/GammonX.DynamoDb/Repository/cache/LobbyRepository.cs)
  owns distributed ticket, reservation, and lobby transitions.
- [LobbyRepository.Pagination](../src/GammonX/GammonX.DynamoDb/Repository/cache/LobbyRepository.Pagination.cs)
  pages candidate tickets and expiring lobbies.
- [LobbyCleanupService](../src/GammonX/GammonX.Server/Services/local/LobbyCleanupService.cs)
  abandons expired pre-start state.
- [MatchLobbyHub](../src/GammonX/GammonX.Server/MatchLobbyHub.cs)
  handles `JoinMatchCommand` and the transition from lobby to session.
- [LobbyRules](../src/GammonX/GammonX.Models/Contracts/cache/matchmaking/LobbyRules.cs)
  defines shared inactivity, lobby-start, and ranked eligibility rules.
