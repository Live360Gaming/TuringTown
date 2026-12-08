# Turing Town: game flow

Turing Town is a social-deduction game. One or two **AI bots** hide among the human players. Everyone fills in a
private form, answers five public questions and taps who seems off, watches one player take the hot seat, argues it
out, and votes once. An AI **show host** writes the content. **The final vote alone decides the game.**

The **server runs the game** (`Services/Games/TuringTown/TuringTownEngine`, one per game). Clients only render the state it
broadcasts and send their own answers, chat lines and votes. For per-game content and AI generation see
[game-data.md](game-data.md); for the Family Friendly toggle see [content-policy.md](content-policy.md).

Turing Town is one game of a **[game night](game-night.md)**: the room plays it and [Witty Bits](witty-bits.md) in the
order the AI team picks, on the same seats, Humans vs AI on points. Winning Turing Town gives the winning side a flat
bonus. The lobby and the night's own stages (Planning, Scoreboard, Finale) are described there.

## Stages

```
(night) → Tutorial → Onboarding
        → RapidFire → Voting → Reveal (suspicion meter)
        → HotTopic → Discussion (hot seat)
        → Discussion (final) → Voting → Reveal (verdict) → Results → (night: Scoreboard or Finale)
```

A `Transition` stage comes before the survey, the five questions, the hot topic, the hot seat (two: who, then the
answer) and the verdict: the TV explains the next part (`data/transitions.js` holds the script),
then sends the `transition-done` action (`{beat}`). It also ends after `TransitionMaxSeconds`, and the leader can skip it.

| Stage | What happens | Ends when | `data` |
|---|---|---|---|
| Tutorial | The TV plays a two-line opening. The form and the run sheet are generated meanwhile. | host calls `TutorialDone` when it ends or is skipped, or the leader skips it (or the safety limit) | none |
| Onboarding | Each human answers the questions on their phone | everyone connected has answered, or time runs out | `{questions: [{id, kind, text, mature, options: [{id, text, mature}], minSelect, maxSelect}]}` |
| RapidFire | Five public questions from the show host. Bots answer too. | everyone connected has answered all five, or time runs out | `{kind, meter, questions}` |
| HotTopic | One more question. Nobody sees the answers. | everyone connected has answered, or time runs out | `{kind, meter, topic}` |
| Transition | The next part is explained | the TV or leader, or the limit | `{beat, hostLine, hotSeat, topic, answer}` (the last three only for the `hotseat` and `answer` beats) |
| Discussion | Anonymous chat, twice: about the hot seat, then the final one. Form answers are never shown. | timer | `{kind, meter, hotSeat, topic, shownAnswer}` |
| Voting | First on the five answers (who seems off), later the deciding vote | everyone required has voted, or time runs out | `{kind, meter, questions, answers, hostLine}` (questions and answers only at the first vote) |
| Reveal | Before the Final: the suspicion meter. In the Final: who was voted out, and whether they were a bot | timer | `{eliminated, wasBot, tally, final, meter, hostLine}` |
| Results | Winner, every role, and whether the hot seat answer was really theirs | host or leader calls `ContinueNight`, or timer | `{winner, roles, hotSeatWasTheirs}` |

- **The hot seat** (`HotSeatDraw`). Every player can be drawn, with a weight of 1 plus 2 per suspicion vote. The answer
  shown under their name is another player's `HotSeatSwapPercent` (75) times in a hundred, never named as theirs;
  otherwise it is their own. The draw sees ids and text only, never a role. Whether it was theirs is told at Results.
- **Suspicion meter.** Each player's share of all votes cast so far. It is built only from votes. Nobody is eliminated
  before the final vote.
- **Winning.** The final vote's plurality is eliminated. A tie goes to whichever of the tied players the meter suspected
  most. **Humans win if that player is a bot**; otherwise, including no verdict, the bots win.
- **The Imposter** (`Imposter`, on by default, with at least `ImposterMinHumans` humans). When the game starts one human
  is secretly made the Imposter: they win personal points for being the first vote's top suspect
  (`ImposterSuspectPoints`) and for being voted out in the final (`ImposterEliminatedPoints`), which still loses the game
  for the humans. It gives every human a reason to act odd, so comparing phones across the room proves nothing. Only
  that player is told: `IRoomBroadcaster.Secret` sends a `Secret` (`{kind: "imposter", title, text, gameId}`) to their
  connection alone, and their join result carries it again (`secret`) while the game runs. Nothing broadcast names the
  Imposter before the Results, where `roles` mark them (`imposter: true`), as does the Finale. Their points go to the
  standings (a personal seat award), never to a team's total. The bots are told one may exist, never who.
- **The show host** (`IShowHost`) writes a run sheet during the Tutorial (five questions, a hot topic, a line per beat)
  and, from the five answers, the hot topic. It is never told a role or a form answer, and the server keeps the timings,
  draw, votes and winner. Anything it writes that fails the checks is replaced by built-in content.
- **Bots.** The night seats them (`GameCatalog.BotCountFor`): Turing Town's own rule is 1 bot for 2-4 humans and 2 for 5
  or more (`TuringTownEngine.BotCountFor`, its module's `SeatRules`), and the night adds enough for four players in all
  (Witty Bits), so 2 humans play with 2 bots. Bots are seated when the night starts, with an alias and
  character from the same pool as humans, and are removed when the night ends.
- **Onboarding questions** are opinions and hot takes ("is a hot dog a sandwich?", "what is the most overrated food?"), and come in three kinds (`kind`): `Text` (free text), `SingleChoice` (pick exactly one of 2-6
  options, usually four, `minSelect = maxSelect = 1`) and `MultiChoice` (3-6 options, pick `minSelect`..`maxSelect`).
  A game asks a fixed mix, one of each by default (`TextQuestions`, `SingleChoiceQuestions`, `MultiChoiceQuestions`).
  Option ids are `a`..`f`, assigned by the server. There is **never a correct answer**: they are private preference
  questions.
- **Era questions** (`EraQuestions`, 1 by default, on top of the mix) ask what someone grew up with ("Which cartoon did
  you grow up with?": The Smurfs / Rugrats / SpongeBob / Bluey). On the wire an era question is an ordinary
  `SingleChoice`, but on the server every option carries the decade it is typical of (`QuestionOption.Era`, one of
  `Eras.All`, never serialized). It never asks for an age, a year or an age range; `QuestionValidator` wants every option
  tagged, a known decade and at least three different ones. The humans' picks become `StyleProfile.Eras` (a count per
  decade, kept by `WithoutAnswers`), and a bot's own pick becomes its `PersonaAnswer.Era` ("grew_up" in its prompt), so it
  keeps its references and slang in the room's era without ever saying it. Built-in ones are in `ScriptedBotAgent`
  (`EraPool`); the AI writes its own in `eraQuestions`.
- **Onboarding answers are private for the whole game.** No state, roster or chat message ever carries a player's
  answers, so nobody (TV or phone) sees what anyone else answered (`AnswerPrivacyTests`). Players may of course say their
  own answers in the chat. The humans' answers go to the bot agent **only for the bot's own form** (written text per
  question, and the option ids the humans picked, with no tokens or player ids) so the bots can answer in the room's voice.
  From the first Discussion on, a bot gets only the style numbers (`StyleProfile.WithoutAnswers`), so it can never quote
  or count another player's answers. A bot's text answer that is a near-copy of a human's
  (`OnboardingAnswerValidator.IsNearCopy`) is still replaced, since twins would stand out if both came up in chat.
- **Waiting is bounded.** A player who disconnects is not waited for. A bot whose agent call fails abstains.

## The secret

Whether a player is a bot is the one thing the game depends on. `Player.IsBot` and the engine's role knowledge stay on
the server; clients only get `PlayerInfo {id, alias, color, characterId, alive, connected, ready, leader}`, made by
one projection (`PlayerSeat.ToInfo`). Roles first appear in `Reveal` (the eliminated player) and `Results` (everyone).
The roster is sorted by alias so seat order is no tell. `SecrecyAndIdentityTests` and `IntegrityTests` serialise every
broadcast and fail if a role or token appears early, or if any field value only bots have. **Never add a role, token
or "is bot" flag to a DTO, a log line sent to clients, or a chat message.**

What the server does so that nothing else gives a bot away (the number of bots is public, which seats are bots is not):
- **The lobby is anonymous.** Bots join only when the game starts, so a name or face seen in the lobby would mark
  everyone else as a bot. In the lobby `Room.GetRoster` lists anonymous seats (`PlayerSeat.ToLobbyInfo`): the id is a
  random lobby key used nowhere else, and alias, color and face are empty. The seats are ordered by that key. Each phone
  finds its own seat through `youKey` in its join result. `ChangeCharacter` returns the caller's own `PlayerInfo`.
- **Bots and humans look the same in a game.** Bots are seated ready, faces are picked the same way for both (from the 7
  human sprites, uniformly, so two players can share a face), and aliases are unique for everyone.
- **Progress counts every seat.** Onboarding counts bots as done, so `total` is the seat count like every other stage.
- **Unmasking is part of a publication.** `Room.SetState(state, unmask)` publishes the stage, its `seq` and the newly
  unmasked ids under one lock, and every state carries the night's `unmasked` list from then on (omitted while it is
  empty). A join builds its result from one `Room.Snapshot()`, so it can never hold an unmasked id that is newer than its
  state. Revealing one bot never names another.

Still visible by design, and reported rather than hidden: a player who misses an answer, times out in Shout Out or
drops is always a human, and so are typing patterns.

**How a bot looks.** Bots are given a human-looking character like everyone else (the server only hands out the
`character_NN` sprites, never the robots), so appearance is no tell. The robot art (`robot_01..03`) is drawn only after
a bot is unmasked, which the client learns from the state's own `unmasked` list (the Reveal that voted a bot out,
Results, and the Finale add to it). The one exception to "no role before the reveal" is that list, the ids of bots
whose reveal has already been published, also in the join result, so a refreshed screen keeps showing them as robots
(see "Unmasking is part of a publication" above).

## Hub contract (`/hubs/game`)

One SignalR group per room code. Clients authenticate with the tokens from `POST /api/room/create` and `/join`.

Server to client:

| Event | Payload |
|---|---|
| `StateChanged` | `{gameId, stage, round, step, endsAtUtcMs, data, seq, stageSeq, unmasked?}`. Always a **full snapshot**, never a delta. `seq` goes up with every publication and `stageSeq` with every new stage (see below) |
| `RosterChanged` | `PlayerInfo[]` (also changes when someone connects, disconnects or is voted out). Anonymous seats in the lobby |
| `ChatMessage` | `{id, playerId, alias, color, characterId, text, sentAtUtcMs, mentions}` (`mentions` = ids of the players it @mentions) |
| `Secret` | `{kind, title, text, gameId}` (the card shows only while that game runs), sent to **one** player's connection only (the Imposter). Never to the group |
| `Typing` | `{playerId, typing}`: a player started or stopped typing in the Discussion. Humans and bots look identical, and the client drops the flag when that player's message arrives, the stage changes, or 30 s pass |
| `Progress` | `{stageSeq, done, total}`: how many seats are done with the stage `stageSeq` (answers or votes). Only sent while that stage is on |
| `SeatTaken` | Sent to the old connection when the same seat joins from a new one. That connection is out of the group, and its calls are refused |
| `GameError` | A generic message when acceptable game content cannot be prepared; the game returns to the lobby |
| `RoomChanged` | `{phase, playerCount, settings: {maxPlayers, familyFriendly}, serverMaxPlayers, minPlayers}`: sent with every roster change, after a settings change and on the way back to the lobby. The join result carries the same as `room` |

**Game actions go through `Act`.** `Act({gameId, stageSeq, action, payload, clientActionId?})` returns
`{ok, code?, message?}`: a refused action is **returned**, not thrown, with a stable `code` and the text to show. Only a
connection that has not joined throws ("Join the room first."). The actor is never in the request: the server takes it
from the connection. The server checks, in this order: a game is running (`NoGame`), it is `gameId` (`WrongGame`), the
action exists (`Invalid`), the sender may send it (`Forbidden`, or `SeatTaken` when another screen has the seat),
`stageSeq` is the current stage entry (`Stale`), the action belongs to this stage (`NotNow`), the payload reads
(`Invalid`), and then the game's own rules (`Rejected`, with the game's words). `Cancelled` means the game ended while
the action was handled. A resend with the same `clientActionId` in the same stage entry gets the first result back.

Each game declares its actions (`IHasActions`, for example `TuringTownActions`). Turing Town's:

| Action | Payload | Who | When |
|---|---|---|---|
| `onboarding` | `{answers}` | player | Onboarding. One `{questionId, text, optionIds}` per question: `text` for a `Text` question, `optionIds` for a choice question. Checked on the server against the questions asked (unknown option, wrong number of picks, text on a choice, over-long or leaky text) |
| `rapid-answer` | `{questionId, text}` | player | RapidFire. `q1` to `q5`, same filters as chat; can be changed until the stage ends |
| `hot-topic` | `{text}` | player | HotTopic. Same filters |
| `transition-done` | `{beat}` | host, or the leader | Transition |
| `chat.send` | `{text}` | living player | Discussion |
| `chat.typing` | `{typing}` | living player | Discussion. Sent while the chat box has text, repeated every 4 s, and `false` on send. Never refused: a late signal is dropped |
| `vote` | `{target}` | living player | Voting. Can be changed until the stage ends |

Before `Act` (up to v0.0.15) each action was its own hub method (`SubmitOnboarding`, `CastVote`, `Buzz`, ...). Those
are gone; a client built before them is reloaded by `ensureLatestBuild` after a deploy.

Client to server (a refused call throws a `HubException` with a readable message):

| Method | Who | When |
|---|---|---|
| `JoinAsHost(roomCode, hostToken)` / `JoinAsPlayer(roomCode, playerId, playerToken)` | host / player | any time. Returns `{state, roster, you, youKey, transcript, serverTimeUtcMs, unmasked, progress, yours, room, secret}`, read in one step (`Room.Snapshot`). `yours` is what this player already did in the current stage (`{stageSeq, submitted, choice, answers}`), for this player only, so a rejoined phone shows its answer or vote instead of an empty form |
| `StartGame()` | host, or the leader player (first human to join) | Lobby. Starts the game night. Refused until `MinPlayers` have joined and all are ready |
| `LeaveRoom()` | player | Any time (the Quit button). In the lobby the seat is freed at once and the next player leads; in a game the player is just away, like a dropped phone. `CloseRoom()` (the TV only; a player who quits, even the leader, only leaves) ends the room for everyone |
| `SetReady(bool ready)` | player | Lobby. Shown on the TV as a green ring and badge |
| `TutorialStep(step)` | host | Tutorial |
| `TutorialDone()` | host, or the leader player (to skip the intro) | Tutorial |
| `Act(request)` | the host or a player | see above |
| `ContinueNight(stageSeq)` | host or leader | Results: on to the night's Scoreboard or Finale. `stageSeq` names the screen the button was on: a press for a screen that is over is refused ("That part is already over."), and a second press for the same screen does nothing, so the night never skips a screen |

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
room and the game's current screen. ESC on the TV asks first (`QuitConfirm`), in the lobby and in a game, since quitting
the TV closes the room for everyone.

A second device with the same seat takes it over (`SeatTaken`), and the first one stops without taking it back.
A seat made by `POST /api/room/join` that never connects is freed after `Game:JoinConnectGraceSeconds` (60), and a room
whose TV never connects is removed after `Game:HostClaimGraceSeconds` (120). The seat stays reserved while disconnected. In the lobby only, a player who is still offline after `Game:LobbyDisconnectGraceSeconds` (default 15) is cleared, their seat is freed and the next player becomes leader; the room stays open (the TV owns it). A player who is away when a night ends gets the same grace once the room is back in the lobby. A room nobody is connected to (no TV, no player) for `Game:AbandonedRoomMinutes` (10) is closed by `RoomSweeper`: its game stops and the code stops working. The host TV shows a banner for every drop, return and clear (`PresenceToast`).

## What a bot knows

A bot knows that **it** is a bot, the rules, and everything a human seat sees: the roster by alias, the chat, and the
Reveal outcomes and tallies. It is not told how many bots there are. While answering its own form it also gets the
humans' onboarding answers as anonymous style samples; after that, only style numbers. It is **never told which other
player is human or a bot**, and with two bots neither knows the other exists. So a bot may accuse or vote for the other
bot without knowing it, and that is intended. Bot requests never carry an `IsBot` flag for anyone (`BotKnowledgeTests`).
Each bot's memory and context are its own: no shared state.

**How a bot votes.** It rates every candidate from 0 to 1 on how much they seem like an AI, from what they said (the
`vote-task` prompt: accusing or being accused is not evidence, and neither is writing differently from the bot), and
`VoteChoice` draws the vote from those ratings: weight `0.15 + score²`, so the strongest suspect is the likely pick, never
a sure one, and two bots draw independently. A bot never votes back at whoever accused it: humans do most of the
accusing, so that would pick out the humans. The scripted bot rates by how much the room has accused each player. Check
it in the playground with `/votes` (`scripts/votes-neutral.txt` should land near chance).

Every request carries a `BotContext` (`Services/Games/TuringTown/Ai/BotContext.cs`): the bot's `BotKey` (a storage key, never put in a
prompt), the bot count, its own persona (its onboarding answers) and latest lines, the other living players by alias, the
finished rounds as the Reveal showed them (`RoundOutcome`, which includes the role of a player who was already voted out,
as every player saw), and a `StyleProfile` of how the humans wrote. For the bot's own form (round 0) the profile also holds
what they picked and short samples of what they wrote (with `TextAnswers`, their answers per text question); from the first
Discussion on it is `WithoutAnswers()`, numbers only. Free text in the style samples is
untrusted player input: `PromptText.Sanitize` strips invisible and direction-changing characters and caps it, and it must
only ever reach a model as quoted data.

## Chat rules

Players are only ever their alias and character. Enforced in `ChatFilter` and the engine, for humans and bots alike:
length limit, per-player rate limit, living players only, Discussion only, and **no contact details, links or
"my name is..."**. Messages also pass `IContentFilter`, the hook for Azure AI Content Safety (currently allows all).
The server cannot detect an arbitrary real name; that is covered by the bots' instructions and by
`QuestionValidator`, which rejects onboarding questions that ask for a name, age, location, school, workplace or contact.

### @mentions

A player is mentioned by writing `@` and their alias exactly, in any letter case, for example `@Purple Mango`. The
server finds them (`TuringTownEngine.FindMentions`) and puts their ids in the message's `mentions`. Rules:
- Only seated players count, never the sender. Anything else is just text. At most `MaxMentionsPerMessage` (3) count,
  and the longest alias is matched first (so `@Red Apple 2` is not read as `@Red Apple`).
- Humans and bots mention the same way. A bot's reply goes through the same parsing and filters.
- **A bot that is mentioned answers soon.** It is woken from its usual wait and replies after a short pause
  (`BotMentionReplyMinDelayMs`/`MaxDelayMs`) instead of ignoring the question. The lines that mentioned it are passed to
  the agent in `ChatRequest.Mentions`, and `ChatRequest.OtherPlayers` lists everyone else by alias (no roles, so a bot
  can mention anyone, including a teammate it cannot identify).
- Screens: on phones, typing `@` opens a list of the other living players (filtered by what follows; tap, or
  arrows + Enter/Tab, inserts `@Alias `), show a message that mentions you in gold,
  and buzz the phone if it can. The TV draws a mentioning message in a golden bubble.

## AI boundary

Two roles, both in `Services/Games/TuringTown/Ai/`, and every call takes the room's `ContentPolicy`:

- `IBotAgent` is a **player**: answer the onboarding form (as text or option ids), say the next chat line, cast a vote.
- `IQuestionGenerator` is **not a player**: it writes the onboarding form (the mix of `Text`, `SingleChoice` and
  `MultiChoice` questions) during the Tutorial. It has no persona and no game context.

- `ScriptedBotAgent` and `BuiltInQuestionGenerator` work offline and are the defaults. They are also the fallbacks.
  The built-in questions (`ScriptedBotAgent.BuiltInQuestions`) are opinion questions of every kind; the scripted bot
  answers every kind validly, picking from what the humans picked. It is built not to be predictable: each bot has its
  own `BotVoice` (casing, punctuation, pet fillers, the odd typo or emoji, how chatty it is, leaning towards how the room
  wrote), chooses what to say by intent from large pools (react, answer, accuse with a reason, defend, joke), brings up
  its own form answers (never anyone else's), never repeats one of its recent lines, and votes weighted towards whoever the room (or an
  accuser of its own) has been pointing at.
- `FallbackBotAgent` and `FallbackQuestionGenerator` wrap a real one and answer with a safe fallback on a timeout or
  error, so a game never stalls. Each kind of call has its own timeout (`AgentTimeouts`). A failed **vote** or **onboarding
  answer** is answered by the scripted agent; a failed **chat** turn is **silence** (a canned line in the middle of an AI
  conversation is a tell); a failed end-of-round call is ignored.
- **Memory.** `IBotMemoryStore` (`Services/Storage/`) holds each bot's own notes under its `BotKey`. It has no way to list
  keys, so an agent can only touch its own. It is in memory, also in production (rooms are lost on restart anyway), and the
  engine clears the game's memory when the game ends.
- **End of round.** After each vote the engine calls `IBotAgent.EndRoundAsync` for every living bot, in the background,
  with the round's public chat, so the agent can condense its notes. It never holds up the Reveal.
- **Pacing.** The engine shortens a bot's pause by how long its agent usually takes (so a slow model does not make it
  slower than its pause), adds length-based typing time at a stable per-bot rate with small variation
  (`BotTypingMsPerChar`, capped by `BotTypingMaxMs`), sometimes leaves an @mention for its next normal turn
  (`BotMentionIgnorePercent`), and with `BotPaceToHumans` never says much more than the humans do. "Typing" is shown
  only once the agent has returned a line, so a bot that stays quiet never shows as typing.
- **The end of a discussion.** In the last `BotLastLineMs` a bot starts no new line (one it could not finish would be
  lost). It just shows the typing animation until the timer runs out and sends nothing, like a person caught
  mid-sentence. A line that is ready near the end is typed faster so it is posted `BotEndMarginMs` before the timer.
- The engine **validates** generated questions (`QuestionValidator`: the mix, option counts, ids and lengths, no
  personal details in a question or an option, nothing mature in a family room) and every answer, human or bot
  (`OnboardingAnswerValidator`). A bad question set is replaced by the built-in one; a bad bot answer is replaced
  per question. Replacements also pass validation and content filtering. The engine searches built-in question alternatives
  for at most two passes and ten seconds; if no acceptable form or bot answer can be prepared, it reports an error and returns
  the room to the lobby.
- **The real agent and generator** (`FoundryBotAgent`, `FoundryQuestionGenerator`) run on Azure AI Foundry when `Ai:Provider=Foundry`. They are
  off by default. Everything about them (configuration, secrets, prompts, limits, abuse protections, testing) is in [ai-agents.md](ai-agents.md).
- At the Results stage the engine can hand the finished game (aliases and game text only) to an opt-in `IGameArchive` (`Storage:ArchiveTranscripts`),
  for tuning the bots. Development enables local JSON files with bot/human labels; other environments default to
  archiving off, and local-file archiving cannot be enabled outside Development. See [ai-agents.md](ai-agents.md#local-training-transcripts).
  No bot ever reads the archive.

## Configuration

The optional `TuringTown` section of `appsettings.json` (`TuringTownOptions`). Defaults:

| Key | Default | Meaning |
|---|---|---|
| `TutorialMaxSeconds` / `OnboardingSeconds` | 180 / 60 | |
| `DiscussionSeconds` / `VotingSeconds` | 120 / 30 | |
| `RevealSeconds` / `ResultsSeconds` | 8 / 30 | |
| `RapidFireSeconds` | 120 | the five questions; 0 skips them and their vote |
| `HotTopicSeconds` / `HotSeatSeconds` | 40 / 60 | 0 for the topic skips the hot seat |
| `HotSeatSwapPercent` | 75 | how often the hot seat shows another player's answer |
| `TransitionMaxSeconds` | 15 | the longest a transition waits for the TV; 0 turns them off |
| `BotRapidMinDelayMs` / `MaxDelayMs`, `BotTopicMinDelayMs` / `MaxDelayMs` | 25000 / 80000, 6000 / 20000 | when a bot's answers come in |
| `WinPoints` | (unset: 1000) | the winning side's bonus. Unset, the older `GameNight:TuringTownWinPoints` is read, then 1000 |
| `RoundPoints` | 100 | what the first round is worth, doubling each round. The side that gains from a vote's top suspect earns it (humans for a bot); added to the win bonus |
| `TextQuestions` / `SingleChoiceQuestions` / `MultiChoiceQuestions` | 1 / 1 / 1 | onboarding questions of each kind |
| `EraQuestions` | 1 | era questions on top (the form length is the sum of all four) |
| `ChatMaxLength` / `AnswerMaxLength` | 200 / 300 | |
| `ChatMinIntervalMs` | 1500 | per-player chat rate limit |
| `BotMessagesPerRound` | 5 | cost control per bot |
| `MaxMentionsPerMessage` | 3 | players one message may @mention |
| `BotMentionReplyMinDelayMs` / `BotMentionReplyMaxDelayMs` | 1500 / 5000 | how soon a mentioned bot answers |
| `BotChatMinDelayMs` / `BotChatMaxDelayMs` | 4000 / 12000 | bots wait a random time so they type like people |
| `BotTypingMsPerChar` / `BotTypingMaxMs` | 120 / 4000 | typing time before a line appears, shown once the line exists |
| `BotLastLineMs` / `BotEndMarginMs` | 6000 / 1000 | in the last 6 s a bot only shows the typing animation (no message); a ready line is typed faster to post 1 s before the end |
| `BotMentionIgnorePercent` | 15 | percent of @mentions a bot leaves for its next normal turn |
| `BotPaceToHumans` | unset | the bot never says much more than the humans (about 1.3x, at least one line). Unset means on for a game on the real AI, off for the scripted bots |
| `BotOwnLinesContext` | 5 | how many of its own latest lines a bot is shown, so it stays consistent |
| `BotVoteMinDelayMs` / `BotVoteMaxDelayMs` | 3000 / 15000 | |

The player limits (`Game:MaxPlayers`, `Game:MinPlayers`) are separate and belong to `GameOptions`. `MaxPlayers` is **4**
for now: 4 humans plus 1 bot is 5 seats. Faces are picked uniformly from the 7 human sprites for humans and bots alike,
so two players can share one (a bot never stands out by taking a face nobody had). The server still refuses to start
when a full room (`GameNight.SeatsFor`: humans plus the night's bots) has more seats than `Characters.All` has faces,
which keeps repeats rare. Raising it to 5 or more brings the second bot, and 8 humans need 10 sprites, so add the art
first (`Models/Characters.cs` and `CHARACTER_KEYS` in `constants.js`; the Preloader loads from the latter). The phone's
character picker scrolls once there are more characters than two rows hold.

## Client

- `core/session.js` `GameSession`: owns the connection and everything the server sent. Scenes read it and listen to its
  events (`state`, `roster`, `chat`, `transcript`, `progress`, `link`), and never create or stop the connection.
  `session.yours()` is what this player already did in the current stage.
- **Async work on a screen.** Phaser reuses a scene object when the scene starts again, so a flag on the scene cannot
  tell an old reply from a new one. Each visit gets a fresh token (`core/stage/visit.js`, `this.visit` on every stage
  screen). An async call keeps the token it started with and checks `this.isCurrent(visit)` after every await, in catch
  and finally, and in timers it creates, so a late reply never touches a later visit.
- **The TV in the background.** `core/background.js` keeps the TV's game running when its window is not in front (no
  audio suspend on blur, and a timer steps the game while the tab is hidden). Browsers still throttle hidden tabs (about
  once a second, once a minute after 5 silent minutes in Chrome, not at all when frozen), and every TV acknowledgement
  has a server deadline, so the game always moves on.
- `core/director.js`: on each `state`, starts the scene named `<GameId><Role><Stage>`, e.g. `TuringTownPlayerVoting`. It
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
- **New game:** see [game-night.md](game-night.md#adding-a-game). Engines share `GameClock` (time and pause),
  `GameStages` (entering a stage, pausing), implement `IGameEngine` and pick the optional capabilities they need
  (`Services/Games/EngineCapabilities.cs`).

## Known limits

- Single instance only (rooms and SignalR groups are in memory).
- The host cannot rejoin a room after a page refresh; the game ends for the room.
- A server restart ends every room; phones are told the game has ended.
- Real names cannot be reliably detected in chat (see Chat rules).
- Some art is still placeholder (tutorial slides).
