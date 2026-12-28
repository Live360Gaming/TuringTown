# Hub contract (`/hubs/game`)

The contract every game shares: how a client joins, the events it gets, the hub methods and how a screen comes back.
Each game's own actions are on its page. `TuringTown.Tests/Baselines/hub.txt` lists every method and event, and a test
fails when the hub changes without it.

One SignalR group per room code. Clients authenticate with the tokens from `POST /api/room/create` and `/join`.

Server to client:

| Event | Payload |
|---|---|
| `StateChanged` | `{gameId, stage, round, step, endsAtUtcMs, data, seq, stageSeq, unmasked?, pausedAtUtcMs?}`. Always a **full snapshot**, never a delta. `seq` goes up with every publication and `stageSeq` with every new stage (see below) |
| `RosterChanged` | `PlayerInfo[]` (also changes when someone connects or disconnects). Anonymous seats in the lobby. Not sent for a call that changes nothing: a join retry from the connection that already holds the seat, or `SetReady` / `ChangeCharacter` with what the seat already has |
| `RoomChanged` | The room snapshot (settings, limits, phase, player count) when settings or limits change, and right after every `RosterChanged` (the count follows the roster). `StateChanged` never carries its own: back in the lobby after a night, the roster that follows brings it |
| `ChatMessage` | `{id, playerId, alias, color, characterId, text, sentAtUtcMs, mentions, round}` (`mentions` = ids of the players it @mentions, `round` = the round it was said in) |
| `Secret` | `{kind, title, text, gameId}` (the card shows only while that game runs; `gameId` `game-night` is the whole night), sent to **one** player's connection only (the night's Saboteur). Never to the group |
| `Typing` | `{playerId, typing}`: a player started or stopped typing in a game's chat. Humans and bots look identical, and the client drops the flag when that player's message arrives, the stage changes, or 30 s pass |
| `Progress` | `{stageSeq, done, total}`: how many seats are done with the stage `stageSeq` (answers, votes or picks). Only sent while that stage is on |
| `YourTurn` | What this player already did, or privately needs to know, in the current stage: the same shape as `yours` in the join result (below). Sent to **one** player's connection only, never to the group. Turing Town uses it for which card is the player's own and, at its Reveal, for `points`, `tookMs`, `total` and `place`: what the round paid them, how long they took, their points so far and their place among the humans (bots have no points, so this is never public) |
| `SeatTaken` | Sent to the old connection when the same seat joins from a new one. That connection is out of the group, and its calls are refused |
| `GameError` | A generic message when a game fails (for example no acceptable content could be prepared). The night skips that game and goes on, see [game-night.md](game-night.md) |
| `RoomClosed` | `reason` (`host` when the TV closed it, `abandoned` when `RoomSweeper` did). The room's code stops working |

**Game actions go through `Act`.** `Act({gameId, stageSeq, action, payload, clientActionId?})` returns
`{ok, code?, message?}`: a refused action is **returned**, not thrown, with a stable `code` and the text to show. Only a
connection that has not joined throws ("Join the room first."). The actor is never in the request: the server takes it
from the connection. The server checks, in this order: a game is running (`NoGame`), it is `gameId` (`WrongGame`), the
action exists (`Invalid`), the sender may send it (`Forbidden`, or `SeatTaken` when another screen has the seat),
`stageSeq` is the current stage entry (`Stale`), the action belongs to this stage (`NotNow`), the payload reads
(`Invalid`), and then the game's own rules (`Rejected`, with the game's words). `Cancelled` means the game ended while
the action was handled. A resend with the same `clientActionId` in the same stage entry gets the first result back.

Each game declares its actions (`IHasActions`); the game's own page lists them (Turing Town's are in
[game-flow.md](game-flow.md#actions)).

**Limits** (`Hubs/HubThrottleFilter.cs`, far above what a phone or the TV does). A connection may make 120 calls per 10 s;
more are refused with "Slow down a little.". After 10 joins refused as gone for good ("Room not found.", "Invalid
player.", "Invalid host token.") the connection is closed. A client address with 60 such refusals within 10 minutes
(`FailedJoinLog`; every phone on one Wi-Fi shares an address) has every join refused with "Slow down a little." and its
connection closed until the oldest refusals are 10 minutes old. That refusal is not final, so the client keeps the seat
and tries again later. Game actions have their own per-seat limit in `GameActionRouter`.

Before `Act` (up to v0.0.15) each action was its own hub method (`SubmitOnboarding`, `CastVote`, `Buzz`, ...). Those
are gone; a client built before them is reloaded by `ensureLatestBuild` after a deploy.

Client to server (a refused call throws a `HubException` with a readable message):

| Method | Who | When |
|---|---|---|
| `JoinAsHost(roomCode, hostToken)` / `JoinAsPlayer(roomCode, playerId, playerToken)` | host / player | any time. Returns `{state, roster, you, youKey, transcript, serverTimeUtcMs, unmasked, progress, yours, room, secret}`, read in one step (`Room.Snapshot`). `yours` is what this player already did in the current stage (`{stageSeq, submitted, choice, choices, answers}`; `choices` when more than one thing can be picked, as in Turing Town's Lineup, where `submitted` means locked in), for this player only, so a rejoined phone shows its answer or vote instead of an empty form |
| `StartGame()` | host, or the leader player (first human to join) | Lobby. Starts the game night. Refused until `MinPlayers` have joined and all are ready |
| `LeaveRoom()` | player | Any time (the Quit button). In the lobby the seat is freed at once and the next player leads; in a game the player is just away, like a dropped phone. `CloseRoom()` (the TV only; a player who quits, even the leader, only leaves) ends the room for everyone |
| `SetReady(bool ready)` | player | Lobby. Shown on the TV as a green ring and badge |
| `ChangeCharacter(characterId)` | player | Lobby. Faces may repeat. Returns the caller's own `PlayerInfo` (the lobby roster is anonymous, so it does not carry the face) |
| `CloseRoom()` | host | Any time. Ends the room for everyone (`RoomClosed`) |
| `SetPaused(bool paused)` | host | During a night: the game being played (`IHasPause`) or the night's own screen. The stage clock stops and nobody can chat, vote or continue until it resumes; the state then carries `pausedAtUtcMs`. ESC on the TV sends it, and every screen shows the pause (`core/pause.js`) |
| `TutorialStep(int step)` | host | Tutorial: shows that step on every screen |
| `TutorialDone()` | host, or the leader player (to skip the intro) | Tutorial |
| `Act(request)` | the host or a player | see above |
| `ContinueNight(stageSeq)` | host or leader | Results: on to the night's Scoreboard, Highlights or Finale; also past the Scoreboard, the Highlights and the Finale. `stageSeq` names the screen the button was on: a press for a screen that is over is refused ("That part is already over."), and a second press for the same screen does nothing, so the night never skips a screen |

`endsAtUtcMs` is the server's clock. Clients compute `serverTimeUtcMs - Date.now()` from the join result and count down
with it, so every screen shows the same time even if a device clock is wrong (`GameSession.msLeft`).

**Ordering.** A client keeps only a state with a higher `seq` than the one it shows, so neither a late broadcast nor a join
result that crossed one can step the screen back.

**Coming back.** Because the state is a snapshot, a phone that drops, refreshes or is closed mid-game just joins again and
renders the current stage. The client:
- keeps the seat in `localStorage` (`core/credentials.js`, 12 hours after last use, renewed while playing);
- reconnects by itself with one coordinator (`core/reconnect.js`: waits of 0, 1, 2, 5 then 10 s, each ±30 %), showing
  "Reconnecting..." and refusing taps until the join result is applied (nothing is queued or sent twice);
- gives up only when the server says the seat or room is gone ("Room not found.", "Invalid player.", "Invalid host
  token."), forgets the seat, and says why on the menu. A network error is always retried and the seat kept.

Opening the site again with a saved seat goes straight back in, unless another tab of the same browser is playing that
seat. Quit is different: the site never reopens a seat by itself after it. In the lobby Quit frees the seat; during a game
the server keeps it (the player is only away), and the phone keeps it apart, so the join form offers that room code and
Join goes back into the same seat (a new seat is refused once a game has started).

The TV keeps its room for its own tab (`core/hostSeat.js`, sessionStorage), so a refreshed TV goes back into the same
room and the game's current screen. ESC on the TV pauses a game (Quit is on that screen) and in the lobby offers to quit; both ask first (`QuitConfirm`), since quitting
the TV closes the room for everyone.

A second device with the same seat takes it over (`SeatTaken`), and the first one stops without taking it back.
`POST /api/room/join` takes `{roomCode, name}`. `name` is optional (`PlayerName`: at most 20 characters, no contact details, the
room's content filter); a refused one answers 400 `invalid_name` and takes no seat. No answer, event or join result carries it
before the Finale's `names` (see [game-night.md](game-night.md#real-names)).
A seat made by `POST /api/room/join` that never connects is freed after `Game:JoinConnectGraceSeconds` (60), and a room
whose TV never connects is removed after `Game:HostClaimGraceSeconds` (120). The seat stays reserved while disconnected. In the lobby only, a player who is still offline after `Game:LobbyDisconnectGraceSeconds` (default 15) is cleared, their seat is freed and the next player becomes leader; the room stays open (the TV owns it). A player who is away when a night ends gets the same grace once the room is back in the lobby. A room nobody is connected to (no TV, no player) for `Game:AbandonedRoomMinutes` (10) is closed by `RoomSweeper`: its game stops and the code stops working. The host TV shows a banner for every drop, return and clear (`PresenceToast`).

