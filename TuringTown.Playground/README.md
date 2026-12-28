# Bot playground

Play Turing Town's rounds against the bots without starting the server, a room or phones. You write and speak for the
humans; the bots write their cards, and after every line you send, each bot gets one turn (it may stay quiet), as in a
Lineup. It calls the bot agent directly (`IBotAgent`), with the same prompts and guard as the game, so a prompt change
shows up here at once.

```sh
# Real model (your user secrets: Ai:Provider=Foundry plus the Foundry:* keys), 3 humans and 1 bot
dotnet run --project TuringTown.Playground

# Offline scripted bots
dotnet run --project TuringTown.Playground -- --provider scripted

# Blind test: 10 rounds of cards with one or two AI cards each, pick the AI's each time, then your score against blind chance
dotnet run --project TuringTown.Playground -- --cards 10

# Are the openers varied? 10 fresh games, each bot's first line into an empty chat
dotnet run --project TuringTown.Playground -- --openers 10 --bots 2 --humans 5

# Replay a script (the same commands you would type), for a before/after comparison of a prompt change
dotnet run --project TuringTown.Playground -- --script TuringTown.Playground/scripts/accused.txt
```

Options: `--provider scripted|foundry`, `--humans <n>`, `--bots <n>`, `--mature`, `--script <file>`, `--cards <n>`,
`--write` (with `--cards`: write the humans' cards yourself instead of built-in answers), `--openers <n>`,
`--show-prompts` (print every prompt sent), `--no-pace`. Input can also be piped in.

**`--cards` is the measure that matters**: a score well above chance means the bots' cards give them away. Built-in human
answers are a rough stand-in for real players, so use `--write` with a few people's real answers before trusting a number.
With `--provider scripted` the number means nothing: the bots draw from the same answers as the stand-in humans.

## Commands

| Command | What it does |
|---|---|
| any text | said by the current human |
| `/as <alias or number>` | speak as another human |
| `/answer <text>` | the current human's card for this round, before `/deal`; the others get a built-in answer |
| `/deal` | the bots write their cards, and all cards are shown |
| `/reveal` | turns the cards over and starts the next round |
| `/round [prompt]` | a new round without a reveal, on your own prompt or a built-in one |
| `/cards` | this round's cards again |
| `/bots [n]` | every bot takes n turns with nobody speaking |
| `{bot1}`, `{human2}`, `{card1}` | in any line, replaced by that player's alias, or by bot 1's card number, so a script can point at a bot |
| `/players`, `/who` | who is playing; `/who` reveals the roles and cards |
| `/prompt`, `/raw` | the last prompt and reply; toggle printing raw model replies |
| `/help`, `/quit` | |

Lines starting with `#` are comments, for scripts.

## How it differs from a real game

- Turns are taken in order instead of on timers, so there is no typing delay or "ignored mention". Pacing is modelled
  as in a real-AI game: a bot that has said about 1.3x a human's lines this round waits unless it was @mentioned,
  so in an empty chat it says nothing (`--openers` still asks for a first line). With two bots, the second joins a
  line or so after the first.
- Cards: each bot sees the answers of at least half the humans (a random part, as in a game where the others are still
  writing) and of the bots before it, and gets a second try before a built-in card stands in. Every bot writes in every
  round here; in a game one or both of the two bots do.
  `--no-pace` turns that off, to see what the model itself does with every turn.
- Every round has a chat, also the first.
- On the real model a failed or slow call is printed, so you see every failure.
- No game night context (`<night>` is null).
- At the end it prints how many model calls and tokens the session used.

Scripts live in `scripts/`. Add one per situation you want to check (an accusation, a jailbreak attempt, a quiet room).
