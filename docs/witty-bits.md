# Witty Bits

A comedy-writing game played as part of the [game night](game-night.md). Everyone, humans and the hidden AI players
alike, writes short funny answers to prompts. The answers to a prompt go head to head with no names shown, and everyone
who did not write them votes for the funnier one. Points go to each player, and through them to their team.

The server runs it (`Services/Games/WittyBits/WittyBitsEngine`); the client screens are in `game/src/minigames/witty-bits/`.

## Stages

```
Tutorial → Writing (round 1) → Matchup ⇄ MatchupResult (one per prompt) → Writing (round 2) → … → Writing (Last Bit) → Matchup → MatchupResult → Results
```

| Stage | What happens | Ends when | `data` |
|---|---|---|---|
| Tutorial | A one-line opening while the prompts are written; the rules are taught as they come up ([narration.md](narration.md#cues)) | host calls `TutorialDone` or the leader skips (or the safety limit) | none |
| Writing | Each player answers their prompts on their phone | everyone connected (and every bot) has answered, or time runs out | `{round, lastBit, assignments: [{promptId, text, playerIds}]}` (never the answers) |
| Matchup | One prompt's answers, with no authors; everyone else votes | everyone required has voted, or time runs out | `{round, lastBit, index, count, prompt, answers: [{id, text, missing}], authors}` |
| MatchupResult | Who wrote what, the votes and the points, and the narrator's line about the favourite (`quip`, or null) | timer | `{round, lastBit, index, count, prompt, answers: [{id, text, missing, authorId, alias, votes, points, sweep}], quip}` |
| Results | Everyone's points this game | host or leader calls `ContinueNight`, or timer | `{standings: [{playerId, alias, points}]}` |

## Rules

- **Pairing.** With N players (at least 4) there are N prompts per paired round. The seats are shuffled once; in round
  *r* prompt *i* goes to seat *i* and seat *i + r*, so everyone answers two prompts a round and faces different players.
- **Paired rounds** (`PairRounds`, 2). Answers are shown as `a`, `b` in a random order. The two authors sit the vote out.
  Points: `MatchupPoints × round × votes / total votes` (1000 split by vote share in round 1, doubled in round 2), plus
  `SweepBonus × round` for an answer that gets every vote. On the TV that answer crashes into the others and knocks
  them off the screen, with a crash (`knockOut` in `core/ui/motion.js`, `shared/sfx/crash_sfx.mp3`, TV only).
- **A missing answer** shows as "No answer" and cannot be voted for. If only one of the two answered, there is no vote:
  that answer wins `ForfeitPoints × round`. If neither did, the prompt is skipped.
- **The Last Bit.** Everyone answers one prompt. Only written answers are shown; everyone votes, but never for their own
  answer. Each vote is worth `LastBitPointsPerVote` (400).
- Votes can be changed until the vote ends. A player who disconnects is not waited for.
- Answers are checked like chat (`ChatFilter`: length, no contact details or links, no "my name is"), then
  `IContentFilter`, with the room's `ContentPolicy`.

## Bots

Bots play exactly like humans and are never labelled: an answer gets its author's alias only after the vote, and nothing
in Witty Bits says whether that alias is a bot (it does not implement `IRevealsSeats`).

- `IWittyBotAgent` writes an answer and votes. A bot writes at a random moment within the stage
  (`BotAnswerMinDelayMs`..`BotAnswerMaxDelayMs`) and votes after a short pause. It is never told who wrote an answer, and
  never offered its own Last Bit answer.
- Its answers pass the same checks as a human's. A bad one is replaced by a scripted answer, which is checked too. A bot
  that was too slow still answers (with a scripted line), so a missing answer is only ever a human's.
- A null or unknown vote is an abstention.
- Every request carries the night's `TeamContext` (see [game-night.md](game-night.md)), so the AI can play to what this
  room has found funny.
- Offline: `ScriptedWittyBotAgent` (canned answers per built-in prompt, a random vote, short canned chat lines). On the real AI:
  `FoundryWittyBotAgent` wrapped in `FallbackWittyBotAgent` (see [ai-agents.md](ai-agents.md)).

## Chat

Everyone can chat while answers are written, voted on and revealed (Writing, Matchup and MatchupResult), on the
phones, by alias only, like Turing Town's chat (the same `ChatMessage` and `Typing` events, `IHasChat` for a
refreshed client). A phone shows the chat once its answers are in, and in a matchup once it has voted (at once for an
author). The TV never shows it, so the answers have the screen. Lines are checked
like answers (`ChatFilter`, then `IContentFilter`), with a short gap between two of one player's.

The bots chat too, so they are not the only quiet players in the room. In each Writing and Matchup stage a bot may
say nothing (`BotChatChancePercent`), else one line after a while (sooner, as a reply, when a human speaks), and after
that only in answer to a human, at most `BotChatLinesPerStage` lines. It shows as typing only once it has a line. A bot is
told the prompts it is answering, or the matchup's prompt and answers (never their authors), and whether one of them is
its own; a line that quotes its own answer, or claims one in its own matchup ("mine"), is dropped. On the real AI the line
comes from `witty-chat-task.md` and passes `BotOutputGuard.CheckChat` like a Turing Town chat line.

Once a matchup's result shows who wrote what, a bot that wrote one of the answers may react to how it did: one quick
line (MatchupResult is only a few seconds long), told its own result (votes, and whether it swept, won, lost or got no
votes) only after the matchup is scored. The result also sets the bot's mood (`BotMoods`, see
[ai-agents.md](ai-agents.md)), which colours its next lines too. Each bot has a private personality (`BotPersonality`),
as in Turing Town. Offline, the scripted bot picks a reaction from a short pool for its result.

## The narrator

When a vote is over, the narrator says something about the room's favourite answer (one of them, in a tie) in a caption on
the TV, once the votes have counted up. It is read aloud too when the server has a voice
(`Speech:Provider`, [narration.md](narration.md#read-aloud-during-a-game)); the caption always stays.

- `IWittyNarrator` gets a prompt and its answers once writing is over, one matchup ahead, and writes a line for **each** answer
  (`witty-narrator-system.md`, call `WittyNarrator`). They stay on the server; only the favourite's goes out, in `quip`.
  A result waits at most `NarratorWaitMs` for a line that is not ready.
- Each line is read ahead, one at a time, while the room votes. A result waits at most `NarratorSpeechWaitMs` for the clip of
  the line that is chosen, and lasts until it has been said. Its id goes out only with the result (`quipSpeech`). The vote is
  counted before that wait, so a late change of vote is refused.
- It is **never told who wrote an answer**, so it cannot hint at a bot. `NarratorGuard` refuses a line that brings up AI,
  bots or humans when the answer itself does not, or names a player; then come `ChatFilter` and `IContentFilter`.
- With no line (offline, too slow, refused), the narrator sometimes quotes the answer with a canned remark (`CannedQuips`,
  `CannedQuipPercent`; none twice in a game). Otherwise the recorded sweep and close-vote gags play as before.
- A clean sweep of two or more votes keeps its spoken gag: the line comes after it (`quipAfterGag`, `NarratorSweepExtraSeconds`).
- In a tie the TV dims the other tied answers when the line comes up (`quipAnswerId`).
- No votes or no vote at all: no line.

## Prompts

`IWittyPromptGenerator` writes `PairRounds × N + 1` prompts, and a few spare ones, before the game starts (`IPreparesContent`,
[game-night.md](game-night.md)). If they are still not ready after the tutorial, the game waits at most `GameClock.ContentWait`
(4 s, or `AiContentWait`, 9 s, on a night with the real AI): a round whose prompts are not ready is played on built-in ones, and the
generated ones come in from the next round. `WittyPromptValidator` checks each one (8-140 characters, no duplicates, no personal details, nothing mature in a family room) and it must pass
`IContentFilter`. The good ones are used and topped up with built-in prompts (`BuiltInWittyPrompts`, with a few answers each for
the scripted bots); a bad one no longer throws the rest away. If not even the built-in ones pass the content filter, the game reports `GameError` and the night skips it.

## Actions

Sent through the hub's `Act` (see [hub-contract.md](hub-contract.md)); the night's own calls (`TutorialStep`, `TutorialDone`,
`SetPaused`) are as in Turing Town.

| Action | Payload | Who | When |
|---|---|---|---|
| `answer` | `{promptId, text}` | player | Writing, for one of your own prompts. Can be rewritten until the stage ends |
| `vote` | `{answerId}` | player | Matchup (`a`, `b`, ...). Refused for an author in a paired matchup, for a missing answer, and for your own Last Bit answer |
| `chat.send` | `{text}` | player | Writing, Matchup, MatchupResult |
| `chat.typing` | `{typing}` | player | Writing, Matchup, MatchupResult |

## Configuration

The optional `WittyBits` section (`WittyBitsOptions`):

| Key | Default | Meaning |
|---|---|---|
| `TutorialMaxSeconds` | 30 | |
| `WritingSeconds` / `LastBitWritingSeconds` | 75 / 50 | |
| `MatchupSeconds` / `MatchupResultSeconds` / `ResultsSeconds` | 25 / 6 / 15 | |
| `PairRounds` | 2 | paired rounds before the Last Bit |
| `AnswerMaxLength` | 80 | |
| `MatchupPoints` / `SweepBonus` / `ForfeitPoints` | 1000 / 250 / 500 | each times the round |
| `LastBitPointsPerVote` | 400 | |
| `BotAnswerMinDelayMs` / `BotAnswerMaxDelayMs` | 6000 / 25000 | |
| `BotVoteMinDelayMs` / `BotVoteMaxDelayMs` | 2000 / 9000 | |
| `ChatMaxLength` / `ChatMinIntervalMs` / `TranscriptLimit` | 200 / 1500 / 200 | |
| `BotChatLinesPerStage` / `BotChatChancePercent` | 2 / 60 | see Chat |
| `BotChatMinDelayMs` / `BotChatMaxDelayMs` | 5000 / 18000 | before a bot's first line in a stage |
| `BotChatReplyMinDelayMs` / `BotChatReplyMaxDelayMs` | 1500 / 5000 | before a reply to a human |
| `BotTypingMsPerChar` / `BotTypingMaxMs` | 90 / 3500 | |
| `BotAnswerTypoPercent` / `BotChatTypoPercent` | 5 / 12 | how many bot answers and chat lines in a hundred get a typing slip (0 = none) |
| `BotChatContextLines` | 15 | recent lines a bot is shown |
| `Narrator` | true | false turns the narrator off |
| `NarratorExtraSeconds` | 2 | how much longer a result stays up when there is a line to read |
| `NarratorSweepExtraSeconds` | 4 | how much longer again when the clean-sweep gag is spoken first |
| `NarratorWaitMs` | 1500 | how long a result waits for a line that is still being written |
| `NarratorSpeechWaitMs` | 2000 | how long a result waits for its line to be read aloud (with `Speech:Provider` on) |
| `CannedQuipPercent` | 30 | how often a canned remark stands in for a missing line |

## Client

- Phones: the Writing form is a real HTML form (like Turing Town's); each answer is sent on its own. The phone
  remembers what it wrote so it can mark "(yours)" in the Last Bit; the server enforces it anyway.
- TV: the prompt on a plate, answer cards (two side by side, or a grid for the Last Bit), then authors, votes and points.
  The Writing screen shows the players, large. The phones use the shared phone chat, `core/ui/PhoneChat.js`, like Turing Town's Lineup: the answers get
  the height they need first and the log takes the rest (`splitForChat`). The cards are `core/ui/AnswerCards.js`.
- Music uses the shared tracks (`core/music.js`) for now (`minigames/witty-bits/music.js`).
