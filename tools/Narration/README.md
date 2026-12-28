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
| `npm run serve` | The **speech service**: reads Shout Out's questions and Witty Bits' narrator aloud during a game, in the same voice, when the server has `Speech:Provider=Kokoro` (on in Development). Listens on `127.0.0.1:5301` (`PORT`, `HOST`), with the voice of the `shout-out` list (`LIST`). Leave it running beside `dotnet run`; without it the words are only shown. `FFMPEG_BIN` names another ffmpeg when `ffmpeg-static` has none. In production the app starts it itself (docs/narration.md, "In production"). |
| `npm test` | The tool's own unit tests. |

A line can name its own `provider`, over its list's or its speaker's.
Each sentence is spoken on its own and joined with a pause (`pauses` in `voice.json`). A line with a `speaker` takes
that character's voice from `cast`.

A cue (category `cue`) must last at most 4 s. `generate` reports a longer one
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
- `src/provider-kokoro.js` and `src/provider-chatterbox.js` (with `py/`): the only files that know a model; both write
  a WAV through `src/wav.js`. See "Chatterbox" below.
- `refs/`: each cast member's reference clip for Chatterbox.
- `out/`: review pages and samples. Git-ignored.

## Adding or changing a line

1. Add the entry to the list, or edit its `transcript`. A new entry needs a `durationMs` (any number); the tool sets it.
2. `npm run generate`, open `out/review.html` and listen.
3. If a word sounds wrong, add it to `pronounce` and generate that line again (`--only`).
4. Commit the MP3s, the list and `generated.json` together. Run `npm test` in `game/` and `dotnet test`.

A change to a list's `voice` or `speed` regenerates every line of that list, so a list keeps one voice.

## Chatterbox: an emotive voice for the town cast

Kokoro has a voice and a speed, nothing more, so its lines can sound flat. **Chatterbox** (Resemble AI, MIT) has an
`exaggeration` control for emotion. It is the second provider (`src/provider-chatterbox.js`). A line uses it when its
settings say `"provider": "chatterbox"`, at the top of `voice.json` or in a `lists` or `cast` block, so each character
can use either one. `serve.js` (live speech) always uses Kokoro, because Chatterbox is far too slow to answer while a
question waits.

Chatterbox clones a voice from a short clip. Each cast member's clip, `refs/<name>.wav` (committed), is made from
their Kokoro voice, so the Mayor still sounds like the Mayor. Chatterbox puts an inaudible watermark in what it makes
(Perth, Resemble's own).

Setup, once, in WSL (about 2 GB with the CPU build of torch; the model downloads into the Hugging Face cache the first
time it runs):

```sh
cd tools/Narration
python3 -m venv py/.venv
py/.venv/bin/pip install -r py/requirements.txt
```

| Command | What it does |
|---|---|
| `npm run refs` | Makes `refs/<name>.wav` for each cast member from their Kokoro voice (`-- --cast mayor` for one, `--all` to make existing ones again). `-- --from <folder>` makes them from recordings instead: a file per character named after it (`mayor.m4a`, any format), trimmed, levelled and cut to 20 s; read 10 to 20 s in character, since the clone copies the pace and energy. A new clip marks that character's Chatterbox lines for regeneration. |
| `npm run compare` | Renders four lines per cast member in Chatterbox at three exaggeration levels, beside the clip the game has now, into `out/compare/index.html`. `-- --cast mayor,neighbor` and `--levels 0.4,0.7` narrow it down. |
| `npm run takes` | Renders three takes (seeds) of every Chatterbox line that needs generating, or of `-- --only key,key`, into `out/takes/index.html` (`--count 5` for more). Each take is a different reading; pick the most natural by ear. |
| `npm run pick -- key=seed ...` | Puts the picked takes in the game: copies the clip, writes `"seed"` on the line (so regenerating gives the same take) and its `durationMs`, and marks it current. A take made with other text or settings is refused. |

Settings, beside the Kokoro ones in `voice.json` (a list or cast block overrides them):

- `ref`: the reference clip, relative to this folder.
- `exaggeration`: emotion, 0.25 (flat) to about 1 (very animated); 0.5 is Chatterbox's default.
- `cfgWeight`: pacing; lower is slower and more deliberate, especially with a high exaggeration.
- `seed`: the same seed gives the same take, so an unchanged line regenerates the same.
- `tempo` (any provider): the finished line's speed, 0.5 to 2, pitch kept (ffmpeg `atempo`); 1 or unset leaves it as
  spoken. Set a character's usual pace in its `cast` block and push a single line faster (hype) or slower (a reveal).
- A single line may set its own `"exaggeration"`, `"cfgWeight"`, `"tempo"` and `"seed"` in its list entry (the game and the
  server ignore these fields).

A Chatterbox line speaks the whole line in one go (it phrases across sentences by itself), so `pauses` does not apply.
Its hash also covers these settings and the reference clip; a Kokoro line hashes as it always did. The worker,
`py/chatterbox_worker.py`, is started once per run and kept loaded.
