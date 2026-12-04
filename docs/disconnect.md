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
| Turn warning/expiry callback | Timer task owned by this process | Timer task still owned by this process |
| Connection presence | No-op deadline-provider update | DynamoDB presence snapshot with a connection generation |
| Disconnect grace timer | In-memory timer | In-memory timer; no durable grace-period schedule |
| SignalR group and event delivery | `IHubContext<MatchLobbyHub>` | The same `IHubContext<MatchLobbyHub>` path |

`PlayerConnection` records and `ICancellationTokenService` are local in both
modes. Distributed mode persists session, lobby, presence, and turn-deadline
data, but does not persist a SignalR `ConnectionId` or the timer task that
executes a deadline. The current server registers plain SignalR and does not
configure a backplane here; shared cache data alone does not route group
messages or callbacks between game-server processes.

Turn deadlines in distributed mode have durable identity and timestamps, but
the game server schedules their warning and expiry callbacks locally. Startup
discovery and cross-host claiming of due deadlines are separate recovery work;
they are not provided merely by selecting `DISTRIBUTED`. A process restart can
therefore leave durable deadline or disconnected-presence records without a
local callback until a later connection or state transition restores one.
Disconnect grace periods themselves are also process-local in both modes.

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
   period has already elapsed, resolve that disconnect before replacing the
   socket and send `ForceDisconnectEvent` to the new connection. Otherwise,
   subtract the completed absence from the remaining grace period and cancel the
   old timer. This prevents a quick reconnect from resetting the full grace
   period.
3. In `DISTRIBUTED` mode, create a fresh connection generation and persist
   `Connected = true` through the session/deadline operation before registering
   the local socket. Keep the generation on the hub connection so its later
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
   `OnConnectedAsync` and commits `Connected = false` together with removing
   the match's turn registrations before proceeding. A
   stopping host, missing generation, or rejected presence update leaves the
   callback without a grace timer or disconnect notification. `LOCAL` mode's
   presence update is an in-memory no-op that succeeds.
3. Cancels the match's turn and bot-recovery timers, records the last-seen UTC
   time, and starts the disconnect grace timer.
4. Sends `PlayerDisconnectedEvent` to the match group with the player's
   last-seen time and remaining grace period.

The default grace period is 30 seconds. When the same player reconnects before
expiry, the elapsed time is deducted from the remaining period. A late or
duplicate callback cannot replace an existing disconnect timer.

## Grace-Period Resolution and Cleanup

When a disconnect timer fires, the lifecycle service acquires the match lease
and rechecks that both the connection ID and timer generation are still
current. In distributed mode, the resulting session mutation also carries the
disconnected connection generation, preventing an old timeout from changing a
session after a reconnect.

- If one participant's grace period expires in a started match while the
  opponent remains available, the disconnected player resigns. The match state
  is committed and the available opponent receives the resulting game/match state.
- If both participants' timers are visible to the same host and both grace
  periods expire, the match is cleaned up without selecting a winner or
  producing a rated result. The first expired timer remains registered locally
  until the other participant returns or their grace period also expires.
- If the match has not started, expiry abandons the lobby and releases its
  reservations instead of recording a game result.
- When a match ends, cleanup sends `ForceDisconnectEvent`, removes current
  sockets from the SignalR group, and cancels outstanding timers. Local mode
  also removes its lobby, session, connections, and participation records.
  Distributed mode retires the durable session and releases its reservations
  through the cache transaction.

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
- Turn registrations use a persisted generation. A local callback checks that
  its token is still current and that DynamoDB still contains the same
  registration generation; a warning is recorded against that generation.
- The `TURN_PRESENCE` item stores connected state and connection generations,
  not SignalR socket IDs. The hub's socket map and disconnect grace timer
  remain process-local.
- Durable registrations survive a process stop, but this code does not scan
  and schedule all due registrations on startup. A reconnect or later session
  transition can restore the relevant local timer; unattended recovery after a
  host failure requires the separate due-work worker.

`MatchEventDelivery` sends to the current process's SignalR client/group APIs.
Deployments with multiple game-server processes must configure and verify
SignalR scale-out independently of the DynamoDB cache provider.

## Relevant Code

- [MatchLobbyHub](../src/GammonX/GammonX.Server/MatchLobbyHub.cs) handles the
  SignalR connect/disconnect callbacks.
- [MatchLifecycleService.Deadlines](../src/GammonX/GammonX.Server/Services/hub/MatchLifecycleService.Deadlines.cs)
  owns host timers, grace-period resolution, and reconnect deadline restoration.
- [LocalTurnDeadlineRegistration](../src/GammonX/GammonX.Server/Services/local/LocalTurnDeadlineRegistration.cs)
  and [DistTurnDeadlineRegistration](../src/GammonX/GammonX.Server/Services/distributed/DistTurnDeadlineRegistration.cs)
  implement the two deadline providers.
- [LocalPlayerConnectionRepository](../src/GammonX/GammonX.Server/Services/local/LocalPlayerConnectionRepository.cs)
  stores the current socket mapping in process memory for either provider.
