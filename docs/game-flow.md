# Turing Town: game flow

Turing Town is "spot the AI's answer". One or two **AI bots** hide among the human players. Each round everyone answers the
same short prompt, the answers go up on the TV as cards with no names, and every player taps the cards they think an
AI wrote (one or two of them, and nobody is told which) and locks in. **The sooner a right pick is locked in, the more it
pays**, and a wrong one costs points. The last round's most-picked card decides the game.

The **server runs the game** (`Services/Games/TuringTown/TuringTownEngine`, one per game). Clients only render the state it
broadcasts and send their own answers, picks and chat lines. For the Family Friendly toggle see
[content-policy.md](content-policy.md); for the AI see [ai-agents.md](ai-agents.md).

Turing Town is one game of a **[game night](game-night.md)**: the room plays it and the other games in the order the AI
team picks, on the same seats, Humans vs AI on points. The lobby and the night's own stages (Planning, Scoreboard,
Finale) are described there.

## Stages

```
(night) → Tutorial → 4 x [ Writing → Lineup → Reveal ] → Results → (night: Scoreboard, Highlights or Finale)
```

About 8.5 minutes at full timers. Nobody is eliminated and nobody sits out.

| Stage | What happens | Ends when | `data` |
|---|---|---|---|
| Tutorial | One spoken line on the TV (the hook). The prompts are written meanwhile | the TV calls `TutorialDone` when it ends, or the leader skips it (or the safety limit) | none |
| Writing | Everyone answers the prompt on their phone, in at most 80 characters | everyone connected has answered, or 40 s | `{round, rounds, prompt, value, skipped}` |
| Lineup | The answers as numbered, shuffled cards. Each player marks any number of them, never their own, and locks in. The phone's button and the TV's title count down what a right one still pays. Chat from round 2 | every human has locked in, or 45 / 70 / 70 / 80 s | `{round, rounds, prompt, value, chat, scoring: {durationMs, fullMs, least, wrongCost}, cards: [{id, text}]}` |
| Reveal | How many picked each card, and which were an AI's; how many players caught one, and the quickest catch. No names. Each phone also shows its player's own time, points, total and place | 12 s | `{round, rounds, prompt, value, cards: [{id, text, picks, wasAi}], spotted, players, fastestMs, final, nextValue, accused}` |
| Results | The winner, every role, the points, and who wrote every card | host or leader calls `ContinueNight`, or 25 s | `{winner, roles, standings, rounds: [{round, prompt, cards: [{text, playerId, alias, wasAi, picks}]}]}` |

- **Rules are taught as they come up.** The hook is one line; the rest are cues in the TV's header (writing, picking,
  speed, double points, the last round). See "Cues" in [narration.md](narration.md#cues).
- **Prompts** come from the show host (`IShowHost`): four during the Tutorial, and a fresh last one written from the room's
  own answers while round 3 plays. The room never waits long for them: a round whose prompt is not ready, or fails the
  checks (`TownPrompts.Problem`, then `IContentFilter`), uses a built-in one (`TownPrompts`).
- **A round with fewer than two human answers** is skipped (one is enough when only one human is still connected): with only
  AI cards on the table a pick would mean nothing, and the author of a lone human card could not help but find the AI. The
  next Writing says so (`skipped`). A skipped last round gives the AI the game.
- **Missing answers.** A player who writes nothing has no card and can still pick. A player who disconnects is not waited
  for, after `DropGraceSeconds` (5) to come back.
- **How many bots.** Always two (`TuringTownEngine.BotCountFor`), so up to 4 humans fill 6 seats.
- **How many AI's cards.** One or two each round, drawn when the game starts (`PlanAiCards`, `TwoAiRoundPercent`), and every
  game has rounds of both kinds. With one, the bots take turns (`WritingBots`), and the bot with no card stays out of the
  chat. The number is **not public**: no state, count or cue says it before the Reveal shows the cards.

## Scoring

`CardScoring` works on cards and picks only. A round is worth V: `RoundPoints` (250), 250, 500, 750.

- **A right pick** pays `V x speed`, in tens. Speed is 1 for the first `FullPointsMs` (5 s, time to read), then falls evenly
  to `LeastPointsPercent` (20 %) when the time runs out. A player has one time for all their picks: when they locked in, on
  the stage's own clock, so a pause does not count. Cards marked but never locked in still count when the time runs out,
  at the least.
- **A wrong pick** costs `WrongPickPercent` of V (50 %), or `WrongPickPercentForTwo` (100 %) with one or two humans,
  whatever the time. A round never pays less than 0. In a simulation where players took 25 s of 70 and an AI's card looked
  a little more like one than a human's (by one standard deviation of the noise), honest play averaged 0.5 to 0.7 of V and
  tapping everything at once 0.5 with 3 humans and 0.25 with 4. With 2 humans there is only one wrong card, so at 50 %
  tapping everything would have averaged a full V; at 100 % it averages half. The better the AI hides, the smaller that
  lead is (`CardScoringTests.Tapping_everything_does_not_beat_honest_play`).
- **Being picked** pays nothing.
- **The AI team:** `V x (1 + least) / 2 x (AI's cards missed / (players x AI's cards)) x AI's cards / (cards - 2)`, as a
  side award. A player who taps one card blindly finds `AI's cards / (cards - 1)` of one, and at middling speed that is
  worth exactly what this pays the AI on average, for any number of humans and AIs. So the humans win a round by being
  better, or faster, than that.
- **Tapping everything is no vote.** Nobody can pick their own card, so a room that tapped every card would always put an
  AI's on top. In the last round a player with more than two picks, or with every card there was (a human's among them), is
  left out of the count of picks (`CardScoring.Votes`). They still score, and the phone warns them.
- **The game:** the last round's most-picked card is the accused. An AI's card means **the humans win**, anything else
  (including no picks) means the AI does, and the winner gets `WinPoints` (1000). An AI's card among the
  most-picked counts even in a tie. A tie between human cards accuses the author picked most in the earlier rounds, or
  nobody.
- **The Saboteur.** When the night has one (a human secretly playing for the AI, see
  [game-night.md](game-night.md#the-saboteur)), their job here is to write like an AI: their card draws picks that cost the others points. The AI team earns
  `SaboteurSuspectPoints` the first time their card tops a round alone and `SaboteurEliminatedPoints` when it is the last
  round's accused (side awards, so nobody's standings point at them). Results still shows them as a human: they are
  revealed at the night's Finale. The bots are told one may exist, never who or whether.

## The secret

Two things stay on the server until Results: **who is a bot, and who wrote which card**. `Player.IsBot` and the
authors never reach a DTO before then; clients get `PlayerInfo {id, alias, color, characterId, alive, connected, ready,
leader}`, made by one projection (`PlayerSeat.ToInfo`). The Reveal marks *cards* as an AI's and never names an author.
`SecrecyAndIdentityTests`, `IntegrityTests` and the Turing Town secrecy tests serialise every broadcast and fail if a
role, token or author appears early, or if any field value only bots have. **Never add a role, an author, a token or an
"is bot" flag to a DTO, a log line sent to clients, or a chat message.**

A third thing waits longer, for the night's Finale: the names players typed when they joined (`Player.RealName`, see
[game-night.md](game-night.md#real-names)). Bots have none, so even a missing one would tell.

What the server does so that nothing else gives a bot away:
- **Card numbers mean nothing.** They are dealt after a shuffle, fresh each round.
- **A phone learns only its own card**, privately (`YourTurn`, see [hub-contract.md](hub-contract.md)), so it can be marked
  and not picked. The join result's `yours` carries the same after a refresh.
- **Bots do not answer first or last on purpose.** A bot starts once half the humans have answered and finishes after a random pause.
- **No early tallies per player.** How often each player's cards were picked is only shown at Results.
- **Progress counts every seat.** A bot counts as locked in after a random pause, whether or not it has a card this round.
  It scores nothing and is never in a tally, and nobody waits for it.
- **The quickest catch has no name.** Bots never have a time, so a name there would clear a player.
- **The lobby is anonymous.** Bots join only when the game starts, so a name or face seen in the lobby would mark
  everyone else as a bot. In the lobby `Room.GetRoster` lists anonymous seats (`PlayerSeat.ToLobbyInfo`): the id is a
  random lobby key used nowhere else, and alias, color and face are empty. The seats are ordered by that key. Each phone
  finds its own seat through `youKey` in its join result. `ChangeCharacter` returns the caller's own `PlayerInfo`.
- **Bots and humans look the same in a game.** Bots are seated ready, faces are picked the same way for both (from the 7
  human sprites, uniformly, so two players can share a face), aliases are unique for everyone, and the roster is sorted
  by alias. Robot art (`robot_01..03`) is drawn only for a bot in the state's `unmasked` list.
- **Unmasking is part of a publication.** `Room.SetState(state, unmask)` publishes the stage, its `seq` and the newly
  unmasked ids under one lock, and every state carries the night's `unmasked` list from then on (omitted while it is
  empty). A join builds its result from one `Room.Snapshot()`, so it can never hold an unmasked id that is newer than its
  state. In Turing Town every bot is unmasked at Results, together.

Still visible by design: a player who misses an answer or drops is always a human, and so are typing patterns. Players in
one room can also say which card is theirs and find the AI by elimination; the clock is the counterweight, since talking
costs points. And they can **count**: the cards on the TV less the people who wrote one is the number of AI's cards. The
server never says it, but the cards have to be shown, so a room that counts knows whether it is one or two.

## Actions

The hub contract every game shares (joining, events, `Act`, coming back) is in [hub-contract.md](hub-contract.md).
Turing Town's actions (`TuringTownActions`):

| Action | Payload | Who | When |
|---|---|---|---|
| `answer` | `{text}` | player | Writing. Same filters as chat; can be changed until the stage ends |
| `pick` | `{cardIds}` | player | Lineup. Everything marked now (may be empty), never your own card. Sent on every change, so the marks count if the time runs out |
| `lock` | `{cardIds}` | player | Lineup. Locks these cards in, at least one. Final: later marks and locks are refused |
| `chat.send` | `{text}` | player | Lineup, from round 2 |
| `chat.typing` | `{typing}` | player | Lineup, from round 2. Sent while the chat box has text, repeated every 4 s, and `false` on send. Never refused: a late signal is dropped |

## The bots

**What a bot knows.** That **it** is an AI, the rules, its own cards and lines, and what everyone sees: the aliases, the
chat, and the earlier rounds as the Reveal showed them (each card, its picks and whether it was an AI's). It also gets
this round's answers so far, with no names, because it has to write a card that sits next to them (another bot's card is
among them and not marked). It is **never told who
wrote a card, which player is a bot, or how many bots there are** (`BotContext`, `BotKnowledgeTests`).

**Writing a card.** `IBotAgent.WriteAnswerAsync` gets the others' answers so far as quoted, sanitised data, and one human
answer whose form it copies (length, capitals, punctuation; never its words). Two bots write one after the other, so they
do not pick the same thing. The card is checked like a human's and must not be a near copy of another one
(`NearCopy`: twins side by side point at the bot). The agent gets two tries, then a scripted card fills in
(`TownPrompts.ScriptedAnswer`). A card that a human later happens to match is replaced when the writing
ends if the prompt is a built-in one; for any other prompt it stays, since the only replacement would be an "idk".

**Chat.** At most `BotMessagesPerRound` (2) lines per Lineup.
- With `BotPaceToHumans` a bot never says much more than the humans do, so in a silent room it is silent too, unless it is
  @mentioned. Of two bots the second needs more human lines before it joins in; which one that is changes every round.
- `BotOutputGuard` drops a line that claims a card ("3 is mine") or points at the bot's own card, true or not.
- A bot's pause is shortened by how long its agent usually takes, and length-based typing time is added at a stable
  per-bot rate. "Typing" is shown only once the line exists, so a bot that stays quiet never shows as typing.
- In the last `BotLastLineMs` a bot starts no new line, and a line that is ready near the end is typed faster, to post
  `BotEndMarginMs` before the timer.

**When the AI is slow or down,** a card comes from the scripted pool and a chat turn is silence: a canned line in the
middle of an AI conversation is a tell.

**How well they hide.** At Results the server logs, per round, how many picks found an AI next to what blind guessing would
score (numbers only). The playground's `--cards` mode measures the same without a room
(`TuringTown.Playground/README.md`). Aim for a rate close to chance.

## Chat rules

Players are only ever their alias and character. Enforced in `ChatFilter` and the engine, for humans and bots alike:
length limit, per-player rate limit, the Lineup only, and **no contact details, links or "my name is..."**. Messages also
pass `IContentFilter` (Azure AI Content Safety when it is on). The server cannot detect an arbitrary real name.

### @mentions

A player is mentioned by writing `@` and their alias exactly, in any letter case, for example `@Purple Mango`. The
server finds them (`MentionParser.Find`) and puts their ids in the message's `mentions`. Rules:
- Only seated players count, never the sender. Anything else is just text. At most `MaxMentionsPerMessage` (3) count,
  and the longest alias is matched first (so `@Red Apple 2` is not read as `@Red Apple`).
- Humans and bots mention the same way. A bot's reply goes through the same parsing and filters.
- **A bot that is mentioned answers soon.** It is woken from its usual wait and replies after a short pause
  (`BotMentionReplyMinDelayMs`/`MaxDelayMs`) instead of ignoring the question. The lines that mentioned it are passed to
  the agent in `ChatRequest.Mentions`, and `BotContext.OtherPlayers` lists everyone else by alias (no roles).
- Screens: on phones, typing `@` opens a list of the other players (filtered by what follows; tap, or
  arrows + Enter/Tab, inserts `@Alias `), show a message that mentions you in gold,
  and buzz the phone if it can. The TV draws a mentioning message in a golden bubble.

## Configuration

The optional `TuringTown` section of `appsettings.json` (`TuringTownOptions`). Defaults:

| Key | Default | Meaning |
|---|---|---|
| `Rounds` | 4 | the last one decides the winner |
| `TutorialMaxSeconds` | 30 | safety limit for the hook |
| `DropGraceSeconds` | 5 | a stage waits this long for a player who just dropped before it goes on without them |
| `WritingSeconds` | 40 | |
| `QuietLineupSeconds` / `LineupSeconds` / `FinalLineupSeconds` | 45 / 70 / 80 | a Lineup without chat, with chat, and the last one |
| `TwoAiRoundPercent` | 50 | how likely a round has two AI's cards, not one. Unless 0 or 100, every game has both kinds |
| `ChatFromRound` | 2 | |
| `RevealSeconds` / `ResultsSeconds` | 12 / 25 | |
| `RoundPoints` | 250 | V; the round before the last is worth twice this and the last three times |
| `FullPointsMs` / `LeastPointsPercent` | 5000 / 20 | how long a right pick pays in full, and the percent it still pays when the time runs out |
| `WrongPickPercent` / `WrongPickPercentForTwo` | 50 / 100 | what a wrong pick costs, in percent of V; the second with one or two humans |
| `WinPoints` | (unset: 1000) | the winning side's bonus. Unset, the older `GameNight:TuringTownWinPoints` is read, then 1000 |
| `SaboteurSuspectPoints` / `SaboteurEliminatedPoints` | 150 / 500 | see Scoring |
| `AnswerMaxLength` / `ChatMaxLength` | 80 / 200 | |
| `ChatMinIntervalMs` | 1500 | per-player chat rate limit |
| `MaxMentionsPerMessage` | 3 | players one message may @mention |
| `BotAnswerMinDelayMs` / `BotAnswerMaxDelayMs` | 2000 / 7000 | a bot's pause once half the humans have answered |
| `BotAnswerLatestMs` | 14000 | with this long left a bot stops waiting for the humans |
| `BotPickMinDelayMs` / `BotPickMaxDelayMs` | 6000 / 25000 | when a bot counts as locked in |
| `BotMessagesPerRound` | 2 | |
| `BotChatMinDelayMs` / `BotChatMaxDelayMs` | 4000 / 12000 | before each line |
| `BotMentionReplyMinDelayMs` / `BotMentionReplyMaxDelayMs` | 1500 / 5000 | how soon a mentioned bot answers |
| `BotMentionIgnorePercent` | 15 | percent of @mentions a bot leaves for its next normal turn |
| `BotTypingMsPerChar` / `BotTypingMaxMs` | 120 / 9000 | typing time before a line appears |
| `BotCardTypoPercent` / `BotChatTypoPercent` | 15 / 12 | how many cards and chat lines in a hundred get a typing slip (0 = none; see [ai-agents.md](ai-agents.md)) |
| `BotLastLineMs` / `BotEndMarginMs` | 6000 / 1000 | see Chat |
| `BotPaceToHumans` | unset | on for a game on the real AI, off for the scripted bots |
| `BotOwnLinesContext` / `BotContextLines` | 5 / 25 | its own and the room's latest lines a bot is shown |
| `TranscriptLimit` | 300 | lines kept for late joiners |

The player limits (`Game:MaxPlayers`, `Game:MinPlayers`) are separate and belong to `GameOptions`. `MaxPlayers` is **4**
for now: 4 humans plus 2 bots is 6 seats. Faces are picked uniformly from the 8 human sprites for humans and bots alike,
so two players can share one (a bot never stands out by taking a face nobody had). The server still refuses to start
when a full room (`GameCatalog.SeatsFor`: humans plus the night's bots) has more seats than `Characters.All` has faces,
which keeps repeats rare. More than 6 humans need more sprites (8 humans need 10), so add the art
first (`Models/Characters.cs` and `CHARACTER_KEYS` in `constants.js`; the Preloader loads from the latter). The phone's
character picker scrolls once there are more characters than two rows hold.

## Client

- `core/session.js` `GameSession`: owns the connection and everything the server sent. Scenes read it and listen to its
  events (`state`, `roster`, `chat`, `transcript`, `progress`, `yours`, `link`), and never create or stop the connection.
  `session.yours()` is what this player already did in the current stage.
- **Async work on a screen.** Phaser reuses a scene object when the scene starts again, so a flag on the scene cannot
  tell an old reply from a new one. Each visit gets a fresh token (`core/stage/visit.js`, `this.visit` on every stage
  screen). An async call keeps the token it started with and checks `this.isCurrent(visit)` after every await, in catch
  and finally, and in timers it creates, so a late reply never touches a later visit.
- **The TV in the background.** `core/background.js` keeps the TV's game running when its window is not in front (no
  audio suspend on blur, and a timer steps the game while the tab is hidden). Browsers still throttle hidden tabs (about
  once a second, once a minute after 5 silent minutes in Chrome, not at all when frozen), and every TV acknowledgement
  has a server deadline, so the game always moves on.
- `core/director.js`: on each `state`, starts the scene named `<GameId><Role><Stage>`, e.g. `TuringTownPlayerLineup`. It
  returns to `Host` / `PlayerLobby` on Lobby. There is no registry: the game exports its scenes (`SCENES` in its `index.js`)
  and `main.js` finds them by folder.
- `core/stage/HostStage.js` and `PlayerStage.js`: base screens (fixed 16:9 TV, and the phone card). Subclasses implement `build()`
  and, on phones, `layout(m)`.
- `core/tutorial/TutorialPlayer.js`: plays an ordered list of steps on the TV. A step is plain data:
  `{id, type: 'animation' | 'slide' | 'video', title?, caption, durationMs, narration?, animation?, image?, video?}`. Animations are
  named (`core/tutorial/animations.js`) so the data holds no code. A `video` step ends when the video does. The host reports
  each step with `TutorialStep` so phones show the same title and caption. The leader's phone has a "Skip intro" button.
  `narration` is an announcer line (an audio key) played on the TV only. `durationMs` is then a minimum: the step also waits
  for the line to end plus a short pause, and a missing or broken clip falls back to the visual timing. The music is ducked
  (`MusicPlayer.duck`, a multiplier on the track's own level) from the first line until the tutorial ends or is skipped.
  The mix (voice level, duck depth, fade times, the pause) is `AUDIO_MIX` in `core/music.js`. Turing Town's lines are in
  `public/audio/turing-town/narration/` and are loaded in the background with the stage music (`loadStageMusic`).

### Add a stage or a game

- **New stage:** add it to `TuringTownStages` and the engine's flow, then add `<GameId>Host<Stage>` and `<GameId>Player<Stage>` scenes.
- **New game:** see [game-night.md](game-night.md#adding-a-game). Engines share `GameClock` (time, pause, running the bots for a stage),
  `GameStages` (entering a stage, pausing), `StageSignal` (ending a stage early) and `SeatPoints` (points per seat), implement `IGameEngine` and pick the optional capabilities they need
  (`Services/Games/EngineCapabilities.cs`).

## Known limits

- Single instance only (rooms and SignalR groups are in memory).
- A server restart ends every room; phones are told the game has ended.
- Real names cannot be reliably detected in chat (see Chat rules).
