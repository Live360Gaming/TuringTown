# Narration

Generates the announcer lines from the narration lists with **Kokoro-82M**, an open voice model (Apache 2.0) that runs
on the CPU. Nothing calls an outside service, and there is no account or cost per line.

It reads every list the game has: `game/src/narration/manifest.json` and each `game/src/minigames/*/data/narration.json`.
For each line that is new or changed it speaks the transcript, trims the silence, sets the loudness (the same for every
line), writes the MP3 to `game/public/audio/<file>` and fills in `durationMs`. You listen, then commit. CI never runs
the model. It only checks the committed clips (`TuringTown.Tests/Night/NarrationTests.cs`).

## Setup (once)

Run it in WSL (Ubuntu) with Node 22 or later:

```sh
cd tools/Narration
npm ci
```

`ffmpeg-static` brings its own ffmpeg. The model (about 330 MB) downloads into the Hugging Face cache the first time a
line is generated.

## Commands

| Command | What it does |
|---|---|
| `npm run status` | Lists each line: `current`, `new`, `transcript` (changed since its clip was made) or `settings` (the voice settings changed). Writes nothing. |
| `npm run generate` | Generates the lines `status` reports, then writes `out/review.html` to listen to them. |
| `npm run generate -- --only welcome,survey` | Generates just those lines. |
| `npm run generate -- --all` | Generates every line. |
| `npm run voices` | Renders three sample lines of a list in ten candidate voices into `out/voices/<list>/index.html`. `-- --list turing-town` picks the list (`night` by default), `--voices a,b` the voices and `--speed 1.1` the speed. |
| `npm run serve` | The **speech service**: reads Shout Out's questions aloud during a game, in the same voice, when the server has `Speech:Provider=Kokoro` (on in Development). Listens on `127.0.0.1:5301` (`PORT`, `HOST`), with the voice of the `shout-out` list (`LIST`). Leave it running beside `dotnet run`; without it the questions are only shown. |
| `npm test` | The tool's own unit tests. |

Each sentence is spoken on its own and joined with a pause (`pauses` in `voice.json`). A line with a `speaker` takes
that character's voice from `cast`.

A transition line must end 3 s before `TransitionMaxSeconds` (Turing Town's options). `generate` reports a longer one
and exits with an error. Shorten the transcript or raise `speed`.

## Files

- `voice.json`: the settings every line shares. These are the model, the `voice`, the `speed` (1.0 is normal), the
  `pronounce` table and the `audio` settings (loudness in LUFS, true peak, silence trim, lead-in and tail, MP3 quality).
  Changing any of them marks every line it affects for regeneration. A block under `lists` (`night`, or a game's folder
  name such as `turing-town`) overrides them for that list's lines, so each list can have its own voice and speed.
- `pronounce`: whole word → a plain respelling, for a word the model says wrong, for example `{"BUZZ": "buzz"}` (in
  capitals it would be spelled out). kokoro-js has no phoneme markup: brackets and slashes would be read aloud, so the
  tool refuses them. Only what the model hears changes. The caption still shows the transcript.
- `generated.json`: for each line, the transcript and the settings hash its clip was made from. Commit it with the
  clips. CI fails if a transcript differs from the one here.
- `src/provider-kokoro.js`: the only file that knows the model. A second provider (for example a model that clones a
  voice) would sit beside it.
- `out/`: review pages and samples. Git-ignored.

## Adding or changing a line

1. Add the entry to the list, or edit its `transcript`. A new entry needs a `durationMs` (any number); the tool sets it.
2. `npm run generate`, open `out/review.html` and listen.
3. If a word sounds wrong, add it to `pronounce` and generate that line again (`--only`).
4. Commit the MP3s, the list and `generated.json` together. Run `npm test` in `game/` and `dotnet test`.

A change to a list's `voice` or `speed` regenerates every line of that list, so a list keeps one voice.
