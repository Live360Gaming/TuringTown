# Game night

A room plays a **game night**: several mini games in a row, **Humans vs AI**. When the host (or the leader) presses
Start, the AI team chooses the order of the games, the same seats play every game, and at the end the side with more
points wins the night. There are three games, [Turing Town](game-flow.md), [Witty Bits](witty-bits.md) and
[Shout Out](shout-out.md) (buzz-in trivia), and a fourth, Close Call (estimation, no AI), that ships disabled; the night
plays every **enabled** one and the AI only chooses the order.

**Turning a game off.** Each game's `game/src/minigames/<id>/data/game.json` has an `"enabled"` flag (true when missing).
The server embeds these files (`GameDefinitions`) and leaves a disabled game out of the night. Turing Town, Witty Bits and Shout Out are enabled; Close Call is not.
Changing a flag needs a rebuild, since the files are compiled into the server.

The server runs the night (`Services/Games/GameNight`, one per room, started by `GameCoordinator`). Each game is an
`IGameModule` registered in `Program.cs` (`AddGames`), which makes a fresh `IGameEngine` for each night; the night plays
them one after another and keeps the score. `GameCatalog` joins the modules with their `game.json` (title, planner blurb,
`enabled`), so neither the night nor the coordinator names a game.

## Picking the games

In the TV lobby the host chooses what tonight is (`RoomSettings.Games`, sent with `PUT /api/room/<code>/settings`
as `games`; phones only see it):

| Pick | What the night does |
|---|---|
| **AI picks** (no games, the default) | every enabled game, in the order the AI team plans (Planning) |
| **A custom order** (several games) | those games in that order: no Planning, but the Scoreboard between games and the Finale |
| **One game** | just that game: no Planning or Scoreboard. `finalReveal` (on by default) adds the Finale after it, so the room learns who the AI was even in a game that never reveals it |

The room's player limits follow the pick. Each game's `game.json` says how many humans it allows (`players`), and the
room allows only what every picked game does (every enabled game when the AI picks), within the server's
`Game:MinPlayers` / `Game:MaxPlayers`. The snapshot's `minPlayers` / `serverMaxPlayers` are those limits, and
`availableGames` lists what the host can pick. A pick is refused if more players have joined than a game allows, or if
its games' limits do not overlap. A room at its maximum follows a new maximum; otherwise the host's limit is kept within
the new range. The bots seated are the same whatever the pick (`GameCatalog.BotCountFor`).

## The Saboteur

The host can also add a **Saboteur** (`RoomSettings.Saboteur`, sent as `saboteur`: `Off`, the default, `On` or
`AiDecides`; a chip on the TV's toggles row). One human, picked at random by the server, secretly plays for the AI team
for the whole night:

- **Who decides.** `GameNight` decides once the order is known (`PickSaboteurAsync`). Nobody with `Off`, with fewer than
  `GameNight:SaboteurMinHumans` humans (4), or for one game with the final reveal off (nobody would ever learn who). With
  `On`, always. With `AiDecides`, the planner answers yes or no (`GameNightPlan.Saboteur`, asked only then); when it
  gives no answer, or the host picked the order so the planner is never asked, the night's dice decide
  (`GameNight:SaboteurChance`, 0.5). The model never picks the person and never learns who it is.
- **Where the role lives.** `Player.IsSaboteur`, set by `Room.AssignSaboteur` and cleared by `Room.ResetToLobby`, and
  copied to the internal `PlayerSeat` (`OnAiSide` is a bot or the Saboteur). It is in no DTO.
- **The card.** Only the Saboteur is told: `IRoomBroadcaster.Secret` sends `{kind: "saboteur", title, text, gameId:
  "game-night"}` to their connection, and their join result carries it again (`GameNight.SecretFor`, before any game's own
  secret), between games too. A `game-night` secret shows in every game (`core/stage/PlayerStage.js`) and is put away at
  the Finale (the night's `showsSecret`).
- **Playing blind.** The Saboteur is never told who the bots are, and the bots never learn who the Saboteur is (Turing
  Town's bot prompt says one human may be secretly working for the AI side, never who or whether).
- **Every screen looks the same** for `On` and `AiDecides`, picked or not: the lobby and Planning say "With enough
  players, a saboteur may be among you." (`saboteurLine`, `core/lineup.js`), and the planner's line is dropped if it talks
  about a saboteur.
- **Revealed at the Finale only:** `roles[].saboteur` is true for them there, and nowhere before.

## Real names

A player can type their name on the join screen. Everyone plays under an alias all night, and the Finale shows each alias with
the name behind it. The name is optional; whoever left it empty is just their alias, and nothing before the Finale says so.
Bots have no name, so one seen any earlier would tell the room who is human:

- It is only on `Player.RealName`, never on `PlayerSeat`, which is what games, prompts, logs and the archive read. Only the
  Finale reads it (`Room.RealNames`), into `FinaleData.names`.
- A single game with the final reveal off has no Finale, so the names stay hidden.
- It stays with the seat for the next night and goes when the seat does. The phone remembers it for the next join
  (`core/playerName.js`).

## Stages

```
Lobby → Planning → game 1 → Scoreboard → game 2 → … → Highlights → Finale → Lobby
```

The night's own stages carry the game id `game-night`; a game's stages carry its own id (`turing-town`, `witty-bits`),
so the client finds every screen by name (`<GameId><Role><Stage>`, see `core/director.js`).

| Stage | What happens | Ends when | `data` |
|---|---|---|---|
| Planning | The AI team picks the order, then the TV shows it with a short line from the AI | the plan has been shown (`PlanRevealSeconds`) | `{order: [{gameId, title}], line}` (`order` is empty while the AI is choosing) |
| *a game* | The game's own stages, ending with its Results | the host or leader continues past the Results | the game's own |
| Scoreboard | Everyone's points so far, what is next, and the team totals once they are public | host or leader calls `ContinueNight`, or timer | `{played, next, standings: [{playerId, alias, points}], teams}` |
| Highlights | Each game's best moments and a few awards (only when the games gave any); nothing is unmasked yet | host or leader calls `ContinueNight`, or timer | `{highlights: [{gameId, game, title, text, detail, playerId, alias}], superlatives: [{title, reason, playerId, alias}]}` |
| Finale | The Humans vs AI totals, the winner (`Humans`, `AI` or `Tie`) and every role | host or leader calls `ContinueNight`, or timer | `{winner, teams: {humans, ai}, standings, roles, goodbye, names: [{playerId, name}]}` |

A game that fails (for example no acceptable content could be prepared) is skipped: the room gets a `GameError`, the
game scores nothing and is not listed as played, and the night goes on to its next screen. A closed room ends the night:
the room goes back to the lobby. The bots leave only then.

## Seats

`GameCatalog.BotCountFor`: enough bots for every registered game, each saying what it needs in its module's `SeatRules`
(the fewest seats, and the fewest bots for a number of humans). Turing Town always needs 2 bots, so that any round can have one or two AI's cards;
Witty Bits needs at least four players in all; Shout Out plays with anyone. So every night has 2 bots. A game switched off in its `game.json` still counts, so the seats never depend on the data. The same seats (alias and
character) play every game of the night, and everyone is back in play at the start of each game (`Room.ReviveAll`).

## Score

A game returns a `GameResult` whose `Awards` go to a seat or to a side; the night adds them up (`GameNight.Score`) and
knows no game's rules.

- **A side award** counts for that side. Turing Town gives its winning side a flat bonus (`TuringTown:WinPoints`, 1000;
  the older `GameNight:TuringTownWinPoints` is still read when it is not set).
- Turing Town also pays **per round** (`TuringTown:RoundPoints`: 250, 250, 500, 750): a player for each AI's card they
  pick, by how fast they locked in (seat awards), and the AI team for the picks that missed (a side award, see
  [Scoring](game-flow.md#scoring)). When the night has a Saboteur, the AI also earns `TuringTown:SaboteurSuspectPoints`
  (150) the first time their card tops a round and `SaboteurEliminatedPoints` (500) when the last round accuses it, as
  side awards: a seat award would show in the standings and point at them.
- **Seat awards** (every game) count in the standings, and give each team the **average** points of its seats,
  so a table of four humans does not beat two bots just by having more players. The Saboteur's seat counts for the AI
  (`PlayerSeat.OnAiSide`).
- The Finale names the side with the higher total.

## Highlights and awards

Each game can hand the night its best moments and the awards it would give (`GameResult.Highlights` and
`Accolades`, optional). The night keeps up to `GameNight.MaxHighlightsPerGame` (2) highlights per game and sends them,
with the players' aliases, **only in the Highlights stage** just before the Finale (`HighlightsData`). It names no role
and unmasks nobody: the winner and every role still come out together, with the Finale.
`Superlatives.Pick` turns the awards into at most 4 `superlatives`: the night's top scorer first ("Player of the night"),
then each award to its best candidate who has none yet, so one player never takes them all.

| Game | Highlight | Award |
|---|---|---|
| Turing Town | "Framed": the human answer most picked as the AI's | "Most suspected" (picks drawn), "Master of disguise" (the AI that drew the fewest) |
| Witty Bits | "Crowd favourite": the answer with the most votes | "Funniest" (votes won) |
| Shout Out | "Stumped the room": a question nobody got right | "Trivia brain" (right answers) |
| Close Call | "Bullseye": the closest guess for its question's size | "Human calculator" (times closest) |

The TV shows them for `HighlightsSeconds` (15 s; the host or leader can move on sooner), and each phone shows its
player's own award. A night whose games gave none goes straight to the Finale.

## The secret across games

Who is an AI must stay hidden until Turing Town reveals it, even when Witty Bits comes first. So:

- Witty Bits shows points per player by alias, like any player, and never says which answers came from the AI.
- The **team totals are hidden** (`teams` is null) on the Scoreboard until every bot has been unmasked. A total that
  matches one player's points would give that bot away. In practice they appear once Turing Town has been played, and
  always at the Finale. While the Saboteur setting is not `Off` they stay hidden until the Finale, whether or not anyone
  was picked: the humans' average would point at the one human it leaves out, and totals shown only on nights without a
  Saboteur would say there is none.
- The join result's `unmasked` list covers the whole night, so a refreshed screen keeps drawing revealed bots as robots
  in the next game.

## The AI team

- **Planner** (`IGameNightPlanner`): the AI team's coach, not a player. It gets the games (id, title, description), the
  aliases and the bot count, and returns the order and a line for the TV. The night checks that the order plays every
  game exactly once, and uses a random order if the plan is missing, slow (`GameNight:PlanningMaxSeconds`) or invalid.
  With the Saboteur setting on `AiDecides` it also answers whether tonight has one (see "The Saboteur").
  The line is sanitised and dropped if it gives the AI away. Offline it is `ScriptedGameNightPlanner`; on the real AI,
  `FoundryGameNightPlanner` (see [ai-agents.md](ai-agents.md)).
- **One side on the scoreboard, but each bot plays alone.** No bot is told how many bots there are or that it has a team
  (see [ai-agents.md](ai-agents.md)). Each game seats fresh agents (nothing a bot knew in
  one game carries over), but every bot request in every game carries the night's `TeamContext` (`NightContext.Snapshot()`): the goal (earn
  as many points as you can), the games and which one is on, the standings, the team totals **only once they are
  public**, and highlights the whole room saw (Turing Town reveals, the answers that won Witty Bits matchups). It never says
  which seat is a bot, so inside Turing Town a bot still does not know who else is one (`BotKnowledgeTests`).
- The real AI or the scripted bots are chosen **once per night** (`NightAiSelector`), so a budget running out never changes
  the bots mid-night.

## Hub calls

| Method | Who | When |
|---|---|---|
| `ContinueNight(stageSeq)` | host or leader | a game's Results, the Scoreboard, the Highlights, or the Finale (back to the lobby). `stageSeq` is the screen the press was made on: it moves the night on once, and a press for a screen that is over is refused |

Pausing works inside a game only; the night's own stages are short.

## Configuration

The optional `GameNight` section (`GameNightOptions`):

| Key | Default | Meaning |
|---|---|---|
| `PlanningMaxSeconds` | 15 | the longest the AI may take to plan; then the order is random |
| `PlanRevealSeconds` | 6 | how long the TV shows the order |
| `ScoreboardSeconds` / `HighlightsSeconds` / `FinaleSeconds` | 12 / 15 / 45 | |
| `SaboteurMinHumans` | 4 | the fewest humans a night needs before one can be the Saboteur |
| `SaboteurChance` | 0.5 | the chance of a Saboteur when the AI decides but gives no answer |

## Adding a game

1. Write an `IGameEngine` (see `WittyBitsEngine` for a small one, `CloseCallEngine` for the smallest; `GameStages` and
   `GameClock` do the stage and pause plumbing (`GameClock.RunStageAsync` runs the bots for a stage and stops them when
   it ends, `GameClock.BotDelay` picks a bot's pause within it), `StageSignal` ends a stage early once everyone is done,
   `SeatPoints` keeps a count per seat (points, or a tally for an accolade), `TutorialGate` a how-to-play and
   `ContinueGate` a Results screen the host continues from; take an `IRandomSource` for every pick, order and bot delay, so a test can pin them). Its `PlayAsync` ends when the game is over and returns a `GameResult`: awards to seats or to a side (see
   "Score" above). It never resets the room. Everything else is opt-in: implement only the capabilities
   in `Services/Games/EngineCapabilities.cs` the game has (`IHasPause`, `IHasTutorial`, `IAwaitsContinue` for a Results
   screen the host continues from, `IHasChat`, `IRevealsSeats`, `IHasSecrets`, `IKnowsYourTurn`, `IWatchesPresence`, `IPreparesContent`).
   With `IPreparesContent` the night makes the engine early and has it start writing its prompts or questions: the first game's
   as soon as the order is known, the next one's while the current game plays. `PlayAsync` uses the same work, so it must not
   rely on anything the constructor read about who is here. A prepared game the night never reaches is cancelled and disposed.
   The hub answers "That is not part of this game." for a capability a game lacks, and the night skips it.
   What players can do is the `IHasActions` capability: a list of `GameActionSpec` (name, who may send it, the stages
   it belongs to, the payload record, the "not now" text; see `ShoutOutActions`) and `HandleAsync`, which returns
   `null` or the game's refusal. The hub's `Act` method checks the seat, game, stage entry and stage before the
   handler runs, so the game checks only its own rules. No hub method is added for a game.
2. Write its `IGameModule` (see `ShoutOutModule`): its id, its `SeatRules`, and `Create(GameContext)`, which makes the
   engine from the night's room, agents and `NightContext` (pass that to its bots). Register it with its options section
   in `Program.cs`: `games.Add<MyGameModule, MyGameOptions>(MyGameOptions.SectionName)`. That line also calls the
   module's static `AddServices`, where a game with AI registers its agents (`services.AddAiAgent<T>(scripted, real)`)
   and its call kinds (`services.AddAiCalls(...)`); the module takes each agent as an `AiAgent<T>` and picks
   `agent.For(context.Ai)`.
   A game never names another game. To use something an earlier game learned, read a night fact
   (`night.GetOrDefault(NightFacts.RoomEras, [])`): facts are declared in core (`Services/Games/NightFact.cs`), any game
   may publish one (`Set` or `Add`), and every reader has a default, because the publisher may not be played. A new
   fact is a core change, the one documented exception.
3. Give it a `data/game.json` with `"id"`, `"name"`, `"planner"` (what the AI planner is told: the rules and how it
   scores) and `"enabled"`. The app does not start if a registered game has no name or planner blurb. The module
   declares the id (`public const string Id`), and a stages class in the game's folder declares its stages as string
   constants (`ShoutOutStages.Question`), so no core file names them. Put the stage data records in the game's folder
   too (no role in any of them). Keep everything in `Services/Games/<Game>/`.
4. Add `minigames/<id>/` on the client; core finds it by folder, so no core file changes:
   - `index.js` exporting `SCENES`, the scenes keyed `<GameId>Host<Stage>` and `<GameId>Player<Stage>` (a tutorial is
     `core/stage/HostTutorial.js` and `PlayerTutorial.js` with the game's steps);
   - `data/cues.js` for the rules it teaches as they come up, shown with `HostStage.teach` (see [narration.md](narration.md#cues));
   - `game.js` exporting `GAME = {id, trackFor}` (the music for each stage, from its `music.js`: a `stageTracks({Stage: TRACK.name})` table), plus the optional hooks
     `narrationScope(state)` and `showsSecret(state)` (see `minigames/games.js`);
   - `api.js` with one function per action, over `session.act(action, payload)`;
   - `data/game.json`, and `data/narration.json` for recorded lines (the same entries as `narration/manifest.json`;
     keys must be unique across games). `game/test/games.test.js` checks the folder.
5. Run the tests: `GameModuleContractTests` plays every registered game on the app's own settings (to the end with
   nobody acting and a player dropping, paused, cancelled) and checks no role field is ever broadcast, and
   `NightOrderTests` plays every order of the games. Regenerate the golden files with `TURINGTOWN_UPDATE_BASELINES=1`:
   `Baselines/stages.txt`, `wire-schemas.txt` and `settings.txt` gain the game's stages, data and settings.

Close Call (`Services/Games/CloseCall/`, `minigames/close-call/`) is the smallest example: no tutorial, no Results
screen, no chat, no AI, and `"enabled": false`, so players never see it. Adding it touched only those two folders, one
line in `Program.cs`, and the documented exceptions: its own tests in `TuringTown.Tests/Games/CloseCall/`, the
regenerated golden files, and (for a game with art) binary assets under `game/public/assets/<game>/`.
