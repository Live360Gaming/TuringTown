# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

TuringTown is a party game: one **host** screen (a TV, fixed 16:9) and many **player** phones/laptops that join with a
room code. It is a single deployable: an ASP.NET Core 11 server that also serves the built Phaser 3 frontend.

## Commands

Frontend (run from `game/`):
- `npm run dev` : Vite dev server. It has **no API proxy** and the client calls `window.location.origin`, so under
  `vite` alone the `/api/*` calls will not reach the server.
- `npm run build` : outputs straight into the repo-root `wwwroot/` (`outDir: '../wwwroot'`, `emptyOutDir`). `wwwroot/`
  is git-ignored. Each build gets an id (`version.json`); a page that loads with an older one reloads once
  (`core/version.js`). Open pages do not reload, but the build empties the `wwwroot/` a running server serves.
- `npm test` : the frontend tests (`node --test`, `game/test/`). `npm run lint` : ESLint with only `no-undef` (`eslint.config.js`):
  a name used with no import builds fine but throws in the browser. Bare browser globals that read like variables
  (`name`, `status`, `location`, ...) are refused too: write `window.location`. CI runs both before the build.

Full stack: `cd game && npm run build`, then from the repo root `dotnet run` (http://localhost:5278, profile `http`).
The server serves `wwwroot/` through `UseDefaultFiles`/`UseStaticFiles`.

Backend (repo root): `dotnet test TuringTown.slnx --configuration Release` is what CI runs. Tests live in
`TuringTown.Tests/` (xUnit). Game rules run on a fake clock (`Harness.cs`), and `HubIntegrationTests` plays a whole
game over real SignalR connections. Single test: `dotnet test TuringTown.Tests -c Release --filter "FullyQualifiedName~<TestName>"` (Release, like
CI and the full run, so the two do not build twice). Test namespaces do not follow the folders (most are just
`TuringTown.Tests`), so filter by class or test name.
The root project's globbing excludes `TuringTown.Tests/**` (see `TuringTown.csproj`); keep that when adding files there.
`TestEnvironment.cs` forces `Ai:Provider=Scripted`, archiving off, content safety off and speech off through environment variables, so
a developer's user secrets never make a test call Azure. A test that needs another setting overrides it in code.
`BotEvalTests` (the real model) is skipped unless `TURINGTOWN_EVAL=1` and the Foundry settings are set
(`TURINGTOWN_EVAL_GAMES` sets how many games it plays, 3 by default).

Bot playground: `dotnet run --project TuringTown.Playground` plays Turing Town's rounds against the bots from the console (real model from user
secrets, or `--provider scripted`), with no server or room. `--cards 10` is a blind test (your score against chance), `--openers 10` checks how varied the opening lines are, and
`--script <file>` replays a scripted chat (see `TuringTown.Playground/README.md`). Use it to try a prompt change. Its
folder is excluded from the root project's globbing like `TuringTown.Tests/`.

UI audit: `tools/UiAudit` (a Playwright console tool; it is in the slnx; CI runs only its short `smoke` mode, one Turing Town game)
plays real nights in real browsers. `capture` pauses at every stage and shoots every viewport against
`tools/UiAudit/coverage.json`; it also has `smoke`, `sizes` (the smallest and biggest rooms), `plain`, `scenarios` (lifecycle, reconnect, the Saboteur) and `background` (the TV out of
focus) modes. Run `dotnet run --project tools/UiAudit -- <mode> --start-server`. See its README for the prerequisites.
Output goes to `tools/UiAudit/out/` (git-ignored). Its folder is excluded from the root project's globbing too.
Run one mode at a time: runs share port 5299, and each deletes its `out/<mode>` first (on Windows that fails while a
shell sits inside it).

Narration: `tools/Narration` (Node, run in WSL; not in CI) generates the announcer MP3s from the narration lists with a
local voice model (Kokoro), one voice and speed per list (and one per town-cast character, `cast`) in its `voice.json`. `npm run generate` there makes only the
new or changed lines and fills in `durationMs`, and `npm run status` lists them. Never hand-edit a `durationMs` or a transcript
without generating: `NarrationTests` checks both against the MP3s and `tools/Narration/generated.json`. See its README.
A line can also use Chatterbox (`"provider": "chatterbox"`, an emotive model with an `exaggeration` setting, cloned
from `refs/<name>.wav`), which needs the Python venv set up in WSL (`py/requirements.txt`); `npm run compare` puts the
two side by side.
`npm run serve` there is the speech service that reads Shout Out's questions and Witty Bits' narrator aloud during a game (`Speech:Provider=Kokoro`,
on in Development only; without the service the questions are just shown).

CI (`.github/workflows/ci.yml`) also builds the Docker image and smoke-tests `/` and `/api/test` with
`scripts/verify-endpoints.sh`. Deploys happen only when a stable GitHub Release is published. See
[docs/RELEASING.md](docs/RELEASING.md).

## Architecture

**Build coupling.** `game/` builds into the ASP.NET `wwwroot/`. The Dockerfile builds the frontend first, then copies
`wwwroot` into the .NET build. Vite uses `base: './'`, so asset URLs in the game must stay **relative** (the game is
served under a sub-path).

**Server** (`Program.cs`, `Controllers/`, `Models/`, `Services/`):
- State is **in memory**: `RoomManager` (singleton) holds a `ConcurrentDictionary<RoomCode, Room>`. Rooms are lost on restart. `RoomSweeper`
  closes a room nobody (no TV, no player) has been connected to for `Game:AbandonedRoomMinutes`; `RoomCloser` is the one
  way a room closes. Room's settings and limits are in `Models/Room.Settings.cs` and its
  presence in `RoomPresence`.
- `Room` owns phase, players, settings and the player-limit rules. Controllers are thin and call `Room` methods; the
  server is authoritative for rules (limits come from `GameOptions`, the `Game` config section, validated on start).
  Every setting's default is in its options class; `appsettings.json` holds only what differs, and
  `TuringTown.Tests/Baselines/settings.txt` lists every key with the value the app ends up with.
- `POST /api/room/create` returns a room code plus a `HostToken`. Host-only calls send it in the `X-Host-Token` header.
  `POST /api/room/join` adds a player (it never creates a room).
- `GET /api/test` is the health check CI and deploy depend on. Do not remove or rename it.
- `Hubs/GameHub.cs` is the SignalR hub at `/hubs/game` (one group per room code); its contract is
  [docs/hub-contract.md](docs/hub-contract.md). After `POST /api/room/join` the client calls `JoinAsPlayer`; the host
  calls `JoinAsHost` with its `HostToken`. A join is one consistent `Room.Snapshot()`, so a late or refreshed client
  renders at once; lobby settings and limits are pushed as `RoomChanged` (nothing polls). Every published state has a
  rising `seq` (clients drop older ones) and a `stageSeq` per stage entry, which `ContinueNight` and `Progress` name, so a
  late or double press never skips a screen. Players act in a game through one hub method, `Act(ActRequest)`
  (`GameActionRouter` checks seat, game, stage entry and stage, then the game's `IHasActions` handler); refusals come
  back as an `ActResult` code.
- **The game night** ([docs/game-night.md](docs/game-night.md)). `StartGame` starts a `Services/Games/GameNight` (one per
  room, via `GameCoordinator`): Planning → each game → Scoreboard → ... → Highlights → Finale → Lobby, Humans vs AI on points, on the
  same seats. Each game is an `IGameModule` (registered with `AddGames` in `Program.cs`, described by its `game.json`)
  that makes an `IGameEngine` (play and cancel; everything else is an opt-in capability, `EngineCapabilities.cs`; with `IPreparesContent` its content is written before its turn), which
  returns a `GameResult` and never resets the room. The optional **Saboteur** is one human, picked at random by the
  night (never by a model), who secretly plays for the AI; it is server only (`Player.IsSaboteur`) until the Finale.
- **The games.** Turing Town (`Services/Games/TuringTown/TuringTownEngine`, spot the AI's answer:
  [docs/game-flow.md](docs/game-flow.md)) walks Tutorial → 4 x (Writing → Lineup → Reveal) → Results: everyone answers a prompt, the
  answers go up as anonymous cards (one or two of them an AI's, and nothing sent before the Reveal says how many), everyone taps the AI's and locks in. A right pick pays more the sooner
  it is locked in, a wrong one costs, and fooling people pays nothing. Witty Bits ([docs/witty-bits.md](docs/witty-bits.md))
  and Shout Out ([docs/shout-out.md](docs/shout-out.md)) live beside it; Close Call (estimation, no AI) ships disabled
  and is the smallest example of a game. All share `GameClock` (`RunStageAsync`: report progress first, then run the stage), `GameStages`, `StageSignal` and
  `SeatPoints`. Timings are each game's config section
  and `GameNight` (all optional).
- **The secret.** **Roles (`Player.IsBot`), and who wrote a Turing Town card, never leave the server before Turing Town's
  Results** (a phone learns only its own card, through the private `YourTurn` event): clients only get `PlayerInfo`,
  and `SecrecyAndIdentityTests` and `IntegrityTests` guard this. A player's own name (`Player.RealName`) waits for the night's Finale. Do not add a role, an author or a token to any DTO. The lobby roster
  is anonymous (`PlayerSeat.ToLobbyInfo`), bots and humans get the same defaults, and unmasking is published together
  with the stage that reveals it (`Room.SetState(state, unmask)`); see "The secret" in docs/game-flow.md. Bots use
  `IBotAgent` (`ScriptedBotAgent` offline). Each bot plays alone: every bot request carries the night's public
  `TeamContext`, which never names a bot or says how many there are. A bot's chat mood follows public game events
  (`Services/Ai/BotMood.cs`: accused, a close round, its Witty Bits result); see docs/ai-agents.md.
- Non-GET requests get `no-store` cache headers via middleware in `Program.cs`. Static files are Brotli/gzip compressed
  (never `/api` or `/hubs`), and `Program.StaticCacheControl` sets their caching: `immutable` for the hashed bundle,
  an hour for art, audio and fonts, `no-cache` for `index.html` and every unhashed `.css` or `.json` (`style.css`,
  `version.json`, the season manifests). The app runs with `InvariantGlobalization`.
- Room create/join are rate limited per client address (`RateLimits:RoomRequestsPerMinute`, the `rooms` policy), and the
  hub has its own limits (`Hubs/HubThrottleFilter.cs`, `FailedJoinLog`: calls per connection, refused joins per
  connection and per address).
- `Services/Storage/`: the `Storage` settings. Turing Town's `IGameArchive` (`Services/Games/TuringTown/GameArchive.cs`) saves
  transcripts only when `Storage:ArchiveTranscripts` is on (in memory, or Azure Blob).
- `Services/Speech/`: `ISpeechSynthesizer` reads text aloud during a game (Shout Out's questions, Witty Bits' narrator). In the `with-voice` image
  `SpeechServiceHost` runs the service beside the app (off by default, docs/narration.md). It is `NoSpeech` unless
  `Speech:Provider=Kokoro`; clips stay in memory (`SpeechClips`) and are served by `GET /api/speech/{id}`.
- Seasonal art: `SeasonProvider` (`Season:Mode`, Auto = Christmas in December) is served by `GET /api/config`.
  `core/season.js` loads it before the art, and a season's `assets/seasons/<season>/manifest.json` lists only the
  texture keys it replaces; everything else keeps the normal art.

**Client** (`game/src/`):
- One Phaser `Game` (`main.js`) with all scenes registered up front: `Boot` → `Preloader` → `MainMenu` → `Host` (the TV
  lobby; its games panel is `scenes/host/GamePicker.js` and its lineup `LobbyLineup.js`), or `Player` (join) →
  `PlayerLobby` (its character picker is `core/ui/CharacterPicker.js`). The game's own screens, one per stage and role, come from each
  `minigames/<game>/index.js` (its `SCENES`; `game-night` is Planning/Scoreboard/Highlights/Finale), which `main.js` finds by folder
  (`import.meta.glob`), so no core file names a game. What core needs to know about a game without its scenes (id, music,
  narration and secret-card hooks) is its `game.js`, found the same way by `minigames/games.js`. A game's actions are
  in its `api.js`, over `GameSession.act` (the hub's `Act`). `HostSettings` and
  `QuitConfirm` are overlay scenes registered after `Host` so they draw on top. ESC on the TV during a night pauses it for everyone
  (`core/pause.js`, the `Paused` overlay, `PauseCover` on phones). A timer outside Phaser (`setTimeout`) that runs during a
  game must use `core/pausableTimers.js`, and server code comparing moments must use `GameClock.GameNow`, or a pause breaks it.
- `core/session.js` `GameSession` owns the hub connection, roster, state and chat, and lives on `game.registry`. Scenes
  read and listen to it; they **never create or stop the connection** (only `leaveToMenu` does). `core/director.js`
  starts the scene for each stage the server announces, found **by name**, `<GameId><Role><Stage>` (for example
  `TuringTownHostLineup`), so there is no scene registry. After a game night the director brings everyone back to
  `Host`/`PlayerLobby`, which reuse the same session. A player's seat is kept in `localStorage` (`core/credentials.js`,
  compare-and-clear, one tab at a time), so a refresh or reopening the site rejoins it (the Preloader goes straight to
  `PlayerLobby`); the TV keeps its room for its own tab (`core/hostSeat.js`, sessionStorage), so a refreshed TV goes
  back into it. The session owns reconnecting (`core/reconnect.js`, one coordinator, no SignalR auto-reconnect): it
  shows "Reconnecting...", refuses `invoke` while down, and gives up only on a definitive server refusal. The TV keeps
  running when not in front (`core/background.js`).
- **Async work in a scene** keeps the visit token it started with (`this.visit`, `core/stage/visit.js`) and checks
  `this.isCurrent(visit)` after every await, in catch/finally and in its timers: Phaser reuses scene objects, so a
  flag reset in `create` would let an old reply touch a new visit. Listeners go through `listen` (removed on shutdown).
- Game screens extend `core/stage/HostStage.js` (TV, fixed 16:9) or `core/stage/PlayerStage.js` (phone card layout) and
  implement `build()` / `layout(m)`. The TV how-to-play is a data-driven step list played by
  `core/tutorial/TutorialPlayer.js` (animation steps; see `minigames/turing-town/data/tutorial.js`).
- **Responsive player layout.** Game screens on phones do not place things at fixed offsets (the join and lobby screens lay out from `measure()` directly). `core/stage/playerMetrics.js` (pure,
  unit tested in `game/test/`) turns the visible area into a size class (`compact` for short screens such as a phone on
  its side or with the keyboard up, `phone`, `tablet`), type and spacing tokens with floors (16px body, 48px touch
  targets) and the content/footer regions. In `layout(m)` a screen calls `setActions([...])` for its buttons (pinned to
  the footer, always reachable), `frame(m)` for the regions, and `stack(items, box)` for the rest (it scrolls through
  `core/stage/ScrollArea.js` when it does not fit; use `scroller.tap` for taps inside it, since a mask does not clip
  input). `m.columns === 2` on a wide short screen. `core/viewport.js` follows `visualViewport` for the iOS keyboard.
  Shared pieces: `core/ui/ChoiceCard.js` (tap cards in a grid), `core/ui/ChatFeed.js` (chat with scrollback), `core/ui/PhoneChat.js` (a phone's chat: log, box and Send), `core/ui/AnswerCards.js` (anonymous answer cards on the TV),
  `core/stage/PlayerTutorial.js` (the "watch the TV" screen), `core/stage/NightScreen.js` (a title, a few lines and the
  leader's Continue), and `createTextButton` variants and `resize` in `core/ui/Button.js`. A phone screen reports on its
  status line with `setStatus`, and sends with `send(call, {sending, sent, latest})`, which shows the server's refusal and
  ignores a reply that comes after the screen moved on (or, with `latest`, after a newer send). A screen that needs the
  keyboard uses the HTML form in `core/ui/DomForm.js`. One-line text is fitted with `core/ui/textFit.js` (`fitOneLine`,
  `cutToFit`) and a wrapping text sized with its `setTextBox`, which sets only what changed (Phaser redraws on every call). The TV's shared pieces: `followProgress()` on `HostStage` (the "3 / 5" in
  the header), `core/ui/standings.js` (a game's final scores) and `core/ui/continue.js` (the Continue button; `pressContinue` for the night's Continue anywhere), and
  `playSound` on `HostStage` for the TV's sound effects. Text that can be long uses Phaser's advanced wrap so long words break. DOM elements
  (`this.add.dom`) are placed by their top-left corner (`setOrigin(0, 0)`): Phaser's cached size, used to centre them,
  lags behind CSS size changes.
- **Teaching.** Games teach by playing: a one-step Tutorial, then each rule as a cue in the TV's header at the moment it
  matters (`HostStage.teach`, `minigames/<id>/data/cues.js`; see "Cues" in docs/narration.md).
- **Animation** goes through `core/ui/motion.js` (`animate`, `popIn`, `fadeIn`, `pulse`, `countUp`, `burst`, `knockOut`; staggered groups use `staggerDelays` from `motionMath.js`):
  under reduced motion or in a scene that is not running it draws the final state and makes no tween, every helper
  writes its final state itself, only scale and alpha move (except `knockOut`, a crash on the TV, where nothing is tapped), and no game logic waits for an animation. Entrances settle
  within 1.2 s and reveals within 2 s (`core/ui/motionMath.js`); UiAudit `capture` runs under reduced motion and checks
  for no animation, `plain` checks the 2 s budget. `npm test` covers `motionMath.js` and
  `motion.js` on a stand-in scene (`theme.js` takes Phaser as a parameter, so neither imports it); the real tweens are
  only seen in UiAudit `plain` (motion on), so run it after changing `motion.js`. Bots and humans always get
  the same animation.
- **TV text** goes on a plate when it sits on the art: `HostStage.platedText` or `drawPlate` (`core/ui/Plate.js`). Screens
  lay content out between `headerBottom` and `narrationTop` (the top of the narration caption while it shows), so
  nothing hides under the header or the caption. Captions go through `core/ui/Caption.js`, one at a time. A
  town-cast gag (`sayGag`, or `fillSilence` for a quiet stretch) waits a moment while another line plays, is skipped if it cannot end within the stage, and ends its caption at `gagBottom`: a screen with a
  button along the bottom places it with `reserveFooter()`, which raises the gag above it.
- The main menu's buttons (`core/ui/MenuButton.js`) keep the painted art for the frame, icon and seasonal decorations
  and draw the words as live text on a screen over the art's own lettering. Its `TEXT_AREAS` table says where that
  lettering is for each season's art: new button art needs an entry there.
- Character art is real: eight human sprites (`character_01..08`) and three robots (`robot_01..03`) in
  `game/public/assets/characters/` (512x512 transparent PNGs; keys in `constants.js`). **Robots are never assigned as a
  player's character**: the server only hands out the human sprites, so a bot looks like any player. The client draws a
  robot only after a bot is unmasked (`GameSession.spriteKey`: the `unmasked` list every state carries from the reveal
  on, or the join result's for a refreshed client). Always draw avatars through `createAvatar` so this holds.
  A tutorial step whose animation does not exist yet draws a placeholder from `core/placeholders.js`.
- Two layouts share one canvas. Boot, menu and **Player** use `Scale.RESIZE` and lay themselves out from the real
  window size. **Host** switches to a fixed 1280x720 (`HOST_*` in `constants.js`) with `FIT`. Switch with
  `enterFullWindow` / `enterFixedSize` in `core/scaling.js`.
- `core/network.js` `NetworkManager` is a small JSON client over `fetch` (base URL, headers, timeout, `NetworkError`).
- Boot loads only the preloader image. Preloader loads what every device draws (hard-coded in `Preloader.js`), shows
  `core/ui/LoadingIndicator`, and offers retry when a file fails. The TV-only art (its background, the lobby
  silhouettes, the table) and sounds (`crash_sfx`, `message_sfx2`) load in `Host.preload`, so phones never fetch them;
  that load offers no retry, so the TV plays them through `HostStage.playSound`, which skips one that is missing.
- Look and feel: `core/theme.js` holds the colors, font stacks and text styles (`textStyle`, `readableOn`); the same values are
  `--tt-*` variables in `game/public/style.css`, which also styles the HTML form inputs. Fonts (Bungee, Nunito Sans, Space
  Mono; SIL OFL) are self-hosted in `game/public/fonts/` and waited for by the Preloader. `installTextDefaults()` (called in
  `main.js`) makes every `add.text` use the UI font. Player names on the TV use `core/ui/Nameplate.js`.
- `core/hostSettings.js` stores the host volume in `localStorage` and applies it as Phaser's global sound volume.
- Music is **TV only**: `core/music.js` (`getMusic(game)`, one crossfading player per game, not tied to a scene) plays
  the track each game's `music.js` picks for its stages (`trackFor`, a `stageTracks` table of `TRACK` names from `core/musicTracks.js`, from its `game.js`, found by `gameId` in `minigames/stageMusic.js`). The host session follows the stage
  (`GameSession.attachDirector`); phones never play music. The Preloader loads no music; `Host` loads every track
  in the background (the lobby track first, and it starts as soon as it arrives). Files are in `game/public/audio/turing-town/music/`; the loop between games is composed by `tools/Music`. The TV tutorial's announcer lines
  (`game/public/audio/turing-town/narration/`) load with them; the music ducks under the voice (`MusicPlayer.duck`), and
  the mix is `AUDIO_MIX` in `core/music.js`. All recorded narration (the night's lines in `game/src/narration/manifest.json`,
  each game's in `minigames/<id>/data/narration.json`, all shared with the server) plays through `core/narration/`,
  with the town cast's gags in `banter.js` and live speech in `live.js`; see [docs/narration.md](docs/narration.md). `npm test`
  in `game/` covers it.

**Content policy.** Anything that produces game content for a room must take a `ContentPolicy` (Family Friendly,
default ON). See [docs/content-policy.md](docs/content-policy.md). The design for per-game data and AI-generated
content (schemas, prompts, tone handling) is in [docs/game-data.md](docs/game-data.md). The bots go through `IBotAgent` and
Turing Town's prompts through `IShowHost`. Both run **offline by default** (`Ai:Provider=Scripted`), and on Azure AI Foundry
when `Ai:Provider=Foundry`, with the scripted agents as the fallback so a game never stalls. How it works, the config and secrets
(`Foundry:Endpoint` / `Deployment` / `ApiKey` are the existing user secrets; managed identity in production), the abuse protections
and the evaluation tests are in [docs/ai-agents.md](docs/ai-agents.md). `AllowAllContentFilter` is still the default
`IContentFilter`; `ContentSafety:Provider=Azure` switches on Azure AI Content Safety.

**Hosting limit.** Rooms, engines and SignalR groups are all in one process's memory, so the app must run as a
**single instance**. Scaling out would need a SignalR backplane and shared room state.

## Conventions specific to this repo

- Keep each file's own line endings: most `game/src` files are **CRLF**, but some (e.g. `scenes/boot/Preloader.js`,
  `scenes/host/overlays/HostSettings.js`) and all of `game/test/` and the server's C# are LF. Never normalize a file you only touch.
  Git Bash `sed -i` rewrites CRLF as LF without saying so: use `sed -b` or the Edit tool on CRLF files. To check a
  file's endings, count them with `perl` in `:raw` mode (`grep -c $'\r'` is unreliable in Git Bash). `.editorconfig`
  sets indentation only, for the same reason.
- `Directory.Build.props` holds the settings every C# project shares; nullable warnings are errors.
- When asked to reorganize or restructure, only **move existing files** (`git mv`) and fix imports. Do not scaffold
  files from a target layout and do not rename files unless asked.
- API testing requests live in `Turing Town Bruno/` (a Bruno collection) and `TuringTown.http`.
