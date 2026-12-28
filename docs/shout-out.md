# Shout Out

A buzz-in trivia game played as part of the [game night](game-night.md). The room votes for categories, then each
question shows on the TV with four answers. The first player to buzz in on their phone picks one: right earns points,
wrong costs points and the question opens up for everyone else. The last questions are worth double. Bots play on
hidden seats like everyone else.

The server runs it (`Services/Games/ShoutOut/ShoutOutEngine`); the client screens are in `game/src/minigames/shout-out/`.

## Stages

```
Tutorial → Categories → (Question ⇄ Buzzed → AnswerReveal) × Questions → Results
```

| Stage | What happens | Ends when | `data` |
|---|---|---|---|
| Tutorial | A one-line opening while the trivia is written; the rules are taught as they come up ([narration.md](narration.md#cues)) | host calls `TutorialDone` or the leader skips (or the safety limit) | none |
| Categories | Everyone (bots too) picks up to `MaxCategoryPicks` of `CategoryChoices` categories | everyone has voted, or time runs out | `{categories: [{id, name}], maxPicks}` |
| Question | The question and its four answers. Buzzing opens at `buzzOpensAtUtcMs` (after `ReadSeconds`, or `RebuzzDelayMs` when it reopens) | someone buzzes, or time runs out | `{index, count, double, category, text, options: [{id, text}], buzzOpensAtUtcMs, freezeMs, out}` |
| Buzzed | The buzzer picks an answer on their phone | they answer, or `AnswerSeconds` pass | the same, plus `buzzerId`, `buzzerAlias` |
| AnswerReveal | The right answer, every buzz and how it went, the top 3 | timer | `{index, count, category, text, options, correctId, attempts: [{playerId, alias, optionId, correct, points}], leaders}` |
| Results | Everyone's points this game | host or leader calls `ContinueNight`, or timer | `{standings}` |

## Rules

- **Categories.** The two most picked (ties at random) plus one wildcard. The questions were written for every category
  on offer before the game starts or, at the latest, during the tutorial and the vote (twice as many as needed), and the vote picks among them. Nobody waits for
  the AI beyond `GameClock.ContentWait` (4 s; `AiContentWait`, 9 s, on a night with the real AI): categories that are late are replaced by built-in ones (and the questions
  written for those), and the game starts on built-in questions until the generated ones are ready.
- **Buzzing.** The first buzz the server receives once buzzing is open wins. A buzz before then is refused and
  freezes the player until `EarlyBuzzLockoutMs` after the opening (not after the press), so mashing is always slower than
  waiting. The phone sends that one press, turns blue and sends no more until it thaws. A wrong answer (or no answer in time) costs `WrongPoints`, puts the player `out`
  for that question, and reopens it for `RebuzzSeconds` after a `RebuzzDelayMs` "get ready", with the same freeze. Nobody buzzing reveals the answer with no points.
- **Points.** A right answer earns `CorrectPoints` (twice in the last `DoubleQuestions`). Each team scores the average
  of its seats (see [game-night.md](game-night.md#score)).
- The right answer's id never reaches a client before the AnswerReveal.

## Bots

Bots never call a model here: a model knows nearly every answer and would buzz at once, which would give it away.
`ShoutOutBotPolicy` decides instead. Each bot knows an answer `BotKnowledgeMin`..`BotKnowledgeMax` of the time (drawn
once per game, a little less on hard questions), buzzes quickly when it knows and rarely, slowly, when it guesses, and
sometimes stays quiet. A bot that knows buzzes 0.3 to 1.9 s after the opening (often under a second) and a guess comes
after 1.5 to 4.5 s, both scaled by a pace (0.7 to 3, from 1.3) that goes up after a bot wins the buzz and down after a human does, so the bots aim
for as many buzzes as their part of the seats, in a quick room and in a slow one. A question on which someone was frozen does not move the pace. Bots also vote in
the category vote, so the progress count never says how many humans there are. It reveals nobody (it does not implement `IRevealsSeats`).

## Categories

The AI makes up the game's categories as it starts (`ITriviaGenerator.CategoriesAsync`; on the real AI the
`TriviaCategories` call, prompts `trivia-categories-system` and `trivia-categories-task`): specific ones such as "90s
cartoons" or "Pizza toppings", pitched at the room's decades and never the ones the room was offered last game
(Shout Out's `Room.GameMemory`). Each belongs to a built-in **genre** (`TriviaCategories.All`, server only), so the
built-in bank can fill its questions. `TriviaCategories.Offer` keeps the usable ones (a name of 3 to 28 characters, not
twice, a known genre, passing `IContentFilter`) with the ids `x1`, `x2`, ... and tops them up with built-in categories,
so there are always `CategoryChoices`. A slow (10 s) or failing call, and offline play, means the built-in categories.

## Questions

`ITriviaGenerator` writes them, once the categories are known. On the real AI, `FoundryTriviaGenerator` (prompts `trivia-system`, `trivia-task`) writes
a few more than needed, pitched at the room's categories and decades (the night fact `NightFacts.RoomEras`; no game
publishes it at the moment, so the default mix of decades is used), and a second call (`trivia-check-task`) answers each
one cold: any question it answers differently is dropped. `TriviaValidator` checks the rest (four distinct answers, a
valid right answer, lengths, a known category, nothing personal, nothing mature in a family room), every question and
answer passes `IContentFilter`, and `BuiltInTrivia` (a hand-written bank tagged by category and decade) fills any gap.
Offline, the built-in bank is all there is.

## Actions

Sent through the hub's `Act` (see [hub-contract.md](hub-contract.md)); the night's own calls (`TutorialStep`, `TutorialDone`,
`SetPaused`) are as in the other games.

| Action | Payload | Who | When |
|---|---|---|---|
| `categories` | `{categoryIds}` | player | Categories. Can be changed until the vote ends |
| `buzz` | `{}` | player | Question |
| `answer` | `{optionId}` | the buzzer | Buzzed (`a` to `d`) |

## Configuration

The optional `ShoutOut` section (`ShoutOutOptions`):

| Key | Default | Meaning |
|---|---|---|
| `TutorialMaxSeconds` / `CategoriesSeconds` | 30 / 20 | |
| `CategoryChoices` / `MaxCategoryPicks` | 6 / 2 | |
| `Questions` / `DoubleQuestions` | 10 / 3 | |
| `ReadSeconds` / `EarlyBuzzLockoutMs` | 3 / 1000 | |
| `BuzzSeconds` / `RebuzzSeconds` / `AnswerSeconds` | 8 / 6 / 6 | |
| `RebuzzDelayMs` | 1500 | "get ready" before a question reopens |
| `RevealSeconds` / `ResultsSeconds` | 5 / 15 | |
| `CorrectPoints` / `WrongPoints` | 500 / 250 | |
| `BotCategoryMinDelayMs` / `BotCategoryMaxDelayMs` | 2000 / 9000 | |
| `BotKnowledgeMin` / `BotKnowledgeMax` | 0.55 / 0.75 | |

## Client

- Phones: a big BUZZ button (grey while the room reads, red once it is open, blue while frozen; Space works on a laptop) that vibrates,
  then four answer buttons for the buzzer only.
- TV: the question on a plate, the answers in a 2x2 grid, the buzzer's avatar, then the right answer in green and wrong
  picks in red.
- Music uses the shared tracks (`core/music.js`) for now (`minigames/shout-out/music.js`).
