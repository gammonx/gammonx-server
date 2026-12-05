# SignalR Connection and Disconnect Handling

This document describes the current `MatchLobbyHub` connection lifecycle and
how it interacts with the `LOCAL` and `DISTRIBUTED` cache providers. The cache
selector controls matchmaking, session, and turn-deadline storage; it does not
make SignalR sockets or their callbacks durable.

## Provider Selection and State Ownership

`GAME_SERVICE__CACHE_TYPE` selects `LOCAL` (the default) or `DISTRIBUTED`.
`DISTRIBUTED` uses the session and lobby HTTP clients to reach Lambda and the
DynamoDB cache table. See the [cache table schema](dynamodb-cache-table.md) and
[stateless implementation notes](poc/stateless-implementation.md).

| State or behavior | `LOCAL` | `DISTRIBUTED` |
| --- | --- | --- |
| Matchmaking, lobby, and match session | Process memory | DynamoDB through the Lambda API |
| Current SignalR connection ID | `LocalPlayerConnectionRepository` in this process | The same process-local repository |
| Turn deadline registration | In-memory cancellation-token registration | Durable DynamoDB registration, checked by generation |
| Turn warning and expiry | Timer task owned by this process | Due work scanned by each game server |
| Connection presence | No-op deadline-provider update | DynamoDB presence snapshot with a connection generation |
| Disconnect grace timer | In-memory timer that resolves the absence | In-memory marker only; a durable reconnect deadline that any game server's worker resolves |
| SignalR group and event delivery | `IHubContext<MatchLobbyHub>` | The same `IHubContext<MatchLobbyHub>` path |

`PlayerConnection` records and `ICancellationTokenService` are local in both
modes. In `DISTRIBUTED` mode, the repository registers only players connected
to this process and the shared bot profiles. Lobbies and sessions loaded from
the cache use detached records for their players, so players connected to
other game servers leave no entry behind. Distributed mode persists session,
lobby, presence, and turn-deadline data, but does not persist a SignalR
`ConnectionId` or the timer task that executes a deadline. The current server registers plain SignalR and does not
configure a backplane here; shared cache data alone does not route group
messages or callbacks between game-server processes.

## Turn Timer Policy

The join window is 60 seconds. Once a player has joined, an outstanding action
has a 60-second window in normal matches, 90 seconds in ranked matches, and
300 seconds in direct bot matches. A warning becomes due halfway through the
window. Only human participants receive turn deadlines.

A roll, move, or undo keeps the current turn's window. A change of obligation,
such as a cube response or acceptance of the next game, creates a deadline for
the new action. An opening-roll tie renews the human players' opening windows.

## Establishing a Connection

The authenticated hub obtains the player ID from the `playerId`,
`NameIdentifier`, or `sub` claim. It obtains the match ID from the `matchId`
query parameter, falling back to the `matchId` claim. Both IDs are required for
the connection flow.

`OnConnectedAsync` proceeds as follows:

1. Acquire the match lease and load the session. If the player is not seated in
   the session, verify that matchmaking still records the player as a
   participant in this match. A connection without a valid participant
   reservation receives `ForceDisconnectEvent`.
2. Check for an outstanding disconnect timer for this player. If the grace
   period has already elapsed, send `ForceDisconnectEvent` to the new
   connection; `LOCAL` mode first resolves that disconnect, while in
   `DISTRIBUTED` mode the deadline worker resolves it. Otherwise, subtract the
   completed absence from the remaining grace period and cancel the old timer.
   This prevents a quick reconnect from resetting the full grace period.
3. In `DISTRIBUTED` mode, create a fresh connection generation and persist
   `Connected = true` through the session/deadline operation before registering
   the local socket. The generation is a version 7 GUID, so its timestamp orders
   the player's connections across game servers. A delayed connect from a
   socket that a newer connection already replaced is rejected. Keep the generation on the hub connection so its later
   disconnect callback can be fenced. If the durable update is rejected, send
   `ForceDisconnectEvent` to the socket. In `LOCAL` mode the presence update is
   a no-op.
4. Replace the player's current process-local connection ID, bind the match
   players to that connection repository, and add a seated participant to the
   match SignalR group.
5. Resume the applicable state:
   - For an active game, send the game state to the group and restore the
     current player's deadline. If it is the bot's interrupted turn, restart
     bot processing from the committed state.
   - Between games, restore deadlines only for human players who have not
     accepted the next game.
   - Before the first game, send the match state and restore start-match
     deadlines for the claimed human seats.
   - If the session has not started, but the lobby still exists, send the
     joining client `PlayerConnectedEvent` with `JoinMatchCommand` and start a
     join deadline when that participant owes one.
   - If neither a usable session nor lobby exists, send
     `ForceDisconnectEvent`.

If the opponent is still inside their disconnect grace period, the reconnecting
player is told that the opponent remains disconnected and receives the
appropriate connection/disconnection events. Turn deadlines remain paused
until the disconnected participant returns or the grace period resolves.

## Handling a Disconnect

`OnDisconnectedAsync` first checks that the callback belongs to the player's
current socket. SignalR can deliver a replaced socket's callback after a new
connection has been registered; a mismatched connection ID is ignored so it
cannot remove the replacement or start another grace timer. Bot connections
are also ignored.

For a current human connection, the hub:

1. Acquires the match lease and avoids creating a duplicate disconnect timer.
   It also verifies the participant or pending reservation still belongs to
   the match.
2. In `DISTRIBUTED` mode, requires the connection generation saved during
   `OnConnectedAsync` and commits `Connected = false` before proceeding. The
   same transaction pauses the match's turn registrations and gives the
   disconnected player a `Reconnect` deadline that ends with their remaining
   grace period. A stopping host, missing generation, or rejected presence
   update leaves the callback without a grace timer or disconnect notification.
   `LOCAL` mode's presence update is an in-memory no-op that succeeds.
3. Cancels the match's turn and bot-recovery timers, records the last-seen UTC
   time, and starts the disconnect grace timer.
4. Sends `PlayerDisconnectedEvent` to the match group with the player's
   last-seen time and remaining grace period.

The default grace period is 30 seconds (`TurnDeadlineRules.DisconnectGrace`).
When the same player reconnects before expiry, the elapsed time is deducted
from the remaining period. A late or duplicate callback cannot replace an
existing disconnect timer.

## Grace-Period Resolution and Cleanup

In `LOCAL` mode, when a disconnect timer fires, the lifecycle service acquires
the match lease and rechecks that both the connection ID and timer generation
are still current.

- If one participant's grace period expires in a started match while the
  opponent remains available, the disconnected player resigns. The match state
  is committed and the available opponent receives the resulting game/match state.
- If both participants' grace periods expire, the match is cleaned up without
  selecting a winner or producing a rated result. The first expired timer
  remains registered locally until the other participant returns or their
  grace period also expires.
- If the match has not started, expiry abandons the lobby and releases its
  reservations instead of recording a game result.
- When a match ends, cleanup sends `ForceDisconnectEvent`, removes current
  sockets from the SignalR group, and cancels outstanding timers. Local mode
  also removes its lobby, session, connections, and participation records.
  Distributed mode retires the durable session and releases its reservations
  through the cache transaction.

In `DISTRIBUTED` mode only the deadline worker resolves an absence, from the
durable `Reconnect` deadline, on whichever game server finds it due. The
outcome does not depend on the host that saw the disconnect, even if it stops,
crashes, or loses a commit race, or if the two players are connected to
different hosts. The in-memory timer only marks the player as away on that
host: it deducts the absence from the grace period on a quick reconnect and
drives the disconnect notifications, then ends when the grace period does
without changing the match. Workers scan once per second. A worker that claims
an expiry but cannot resolve it releases the claim, so the next scan retries it.
If a worker stops after claiming an expiry, another can take over when the claim
becomes due again.

- An unstarted lobby or session is abandoned.
- In a started match, the absent player resigns and the opponent wins.
- If the opponent is also absent, the worker waits until the opponent's
  deadline expires too, then ends the match without a winner or rated result.
  If the opponent reconnects first, the absent player resigns.
- A reconnect after the deadline has expired is rejected and receives
  `ForceDisconnectEvent`; the worker resolves the absence instead. The hub
  sends the same event when its local marker already shows the absence as
  expired.

Every resolution is fenced by the deadline generation, so it fails if the player
reconnected in the meantime, and a resolution that loses a race is retried
with a fresh lease.

After cleanup, SignalR may still invoke `OnDisconnectedAsync` for an old
socket. In local mode the connection record has been removed. In distributed
mode the retired session and released reservation make the callback ineligible
for a disconnect timer, and its process-local connection record is removed.
The callback must not restart grace handling or be treated as a cleanup failure.

## Operational Differences

### `LOCAL`

- Matchmaking, sessions, connections, and deadline registrations live only in
  the server process.
- Deadline validity is based on the currently registered cancellation-token
  source. Replacing or cancelling that source supersedes the old callback.
- A process restart loses the match state, connection map, and all timers.

### `DISTRIBUTED`

- Matchmaking and session state are read from and committed to DynamoDB through
  Lambda. Session mutations and their turn-deadline/presence changes are
  conditionally committed together.
- Within one game server, match leases are exclusive per match, as in `LOCAL`:
  a lease loads the session only after earlier leases of that match are
  disposed. Across game servers, a commit fails with a conflict when the
  committed revision changed since the lease loaded it.
- When the first commit of a hub command conflicts, the hub runs the command
  again with a fresh lease, up to three attempts. This covers every command
  that changes the match, from `JoinMatch` to the doubling-cube commands. Each
  of them commits before it notifies clients or calls the bot, so a repeated
  attempt cannot apply anything twice. A conflict after an earlier commit, for
  example in the bot turn that follows a player's command, is not retried.
- When the attempts run out, the client receives the command's error event and
  should read the current state again. `OnConnectedAsync` and
  `OnDisconnectedAsync` are not retried, because they update presence and
  timers before they commit.
- Each game server scans due turn registrations at startup and every second
  while it sees activity. After the idle timeout it parks the scan until the
  next connect, hub call, or API request; see
  [Idle background workers](matchmaking-lobby.md#idle-background-workers).
  It claims a due warning when its delivery provider resolves the current
  recipient. If delivery is interrupted, another attempt can claim the
  warning when the lease expires. Retries carry the same `eventId` in the
  `TurnTimerEvent` payload. Warnings are eligible only before turn expiry.
- Workers use Lambda’s UTC cutoff to distinguish warnings from expirations.
  A worker claims an expiry before loading the session and its game history.
  If a concurrent command changes the revision, the worker rechecks the claim
  before reloading. The [cache table guide](dynamodb-cache-table.md#turn-deadlines-and-presence)
  describes the claim and takeover interval.
- The `TURN_PRESENCE` item stores connected state and connection generations,
  not SignalR socket IDs. The hub's socket map and in-memory grace timer remain
  process-local; only the durable `Reconnect` deadline resolves an absence,
  on any game server.

`MatchEventDelivery` sends to the current process's SignalR client/group APIs.
The durable timeout is committed before that delivery. A player on another
host can read the updated state through the hub.
Deployments with multiple game-server processes must configure and verify
SignalR scale-out independently of the DynamoDB cache provider.

## Relevant Code

- [MatchLobbyHub](../src/GammonX/GammonX.Server/MatchLobbyHub.cs) handles the
  SignalR connect/disconnect callbacks.
- [MatchLifecycleService.Deadlines](../src/GammonX/GammonX.Server/Services/hub/MatchLifecycleService.Deadlines.cs)
  owns local turn timers, grace-period resolution, and timeout actions.
- [LocalTurnDeadlineRegistration](../src/GammonX/GammonX.Server/Services/local/LocalTurnDeadlineRegistration.cs)
  and [DistTurnDeadlineRegistration](../src/GammonX/GammonX.Server/Services/distributed/DistTurnDeadlineRegistration.cs)
  implement the two deadline providers.
- [DistTurnDeadlineWorker](../src/GammonX/GammonX.Server/Services/distributed/DistTurnDeadlineWorker.cs)
  scans distributed registrations and processes due warnings and expirations.
- [LocalPlayerConnectionRepository](../src/GammonX/GammonX.Server/Services/local/LocalPlayerConnectionRepository.cs)
  stores the current socket mapping in process memory for either provider.
