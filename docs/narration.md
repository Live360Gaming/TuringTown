# Narration

132 lines, played on the **TV only**. Phones never load or play them. They are generated from their transcripts by
`tools/Narration` with Kokoro-82M, an open voice model (Apache 2.0) that runs locally, in the `am_puck` voice at
speed 1.1 for the night and every game. Each list (the night's, each game's) can have its own voice and speed in
`tools/Narration/voice.json`. Each sentence is spoken on its own and joined with a pause (400 ms, 500 ms after `?` or
`!`), so lines do not run sentence into sentence. The town cast's gags (below) are voiced with Chatterbox instead, an
emotive model (MIT) with an `exaggeration` setting, cloned from each character's Kokoro voice (`tools/Narration/refs/`),
so they keep their voices and gain feeling; see the tool's README. A line with `"provider": "kokoro"` in its list is a plain
Kokoro one (the "quiet stretch" gags below: take the field out and generate to voice them like the rest). Turing Town, Witty Bits and Shout Out open with one spoken line; Close Call has
no intro stage.

The **gags** are said by a town cast, each its own voice (`cast` in `voice.json`): the Announcer (`am_puck`), the Mayor
(`bm_george`), the Nosy Neighbor (`af_bella`) and the Town Computer (`am_echo`). A gag line names its `speaker`, and
its caption shows who is talking. They never cut in on another line: a gag waits up to 3 s for it to end, then is skipped
(`sayWhenQuiet`, `core/narration/banter.js`). Only a gag that can be said in full before the stage ends is picked, and none
comes again until its pool has been heard (`GagPicker`).

## Town cast

Each character has one voice in the writing too. A new gag should sound like exactly one of them:

| Speaker | Who they are | Sounds like |
|---|---|---|
| `announcer` | Game-show host, all hype | "Clean sweep! Every! Single! Vote!" |
| `mayor` | Pompous, takes credit for everything, always campaigning | "Unanimous! I haven't seen that since my last election." |
| `neighbor` | Nosy gossip who keeps lists and suspects everyone | "Every vote? Who did they bribe?" |
| `computer` | Deadpan, a little too interested in the humans | "Correct. Impressive. For a human." |

Where they speak (a pool per moment, one line per character at least):

| Category | When | Screen |
|---|---|---|
| `lobby_join`, `lobby_wait`, `lobby_ready` | Players join, the room waits, everyone is ready | `scenes/host/Host.js` (`LobbyBanter`) |
| `night_start` | The night begins | game-night Planning |
| `scoreboard` | Between games | game-night Scoreboard |
| `highlights` | The night's awards come up | game-night Highlights |
| `game_end` | A game's final scores (each game its own pool) | `drawFinalScores` (Witty Bits, Shout Out, Close Call) |
| `bot_caught`, `bots_escaped` | Turing Town's result, after the ending line | Turing Town Results |
| `sweep`, `close_matchup` | A matchup won by every vote (after the crash), or by one vote (half the time), when the narrator has no line of its own; a sweep of two or more votes is always said, before the line ([witty-bits.md](witty-bits.md#the-narrator)) | Witty Bits MatchupResult |
| `writing_hurry` | Answers still coming in | Witty Bits Writing |
| `nobody_buzzed`, `buzz_right`, `buzz_wrong` | Nobody buzzed; or, 40% of the time, after a buzz | Shout Out AnswerReveal |

The **quiet stretches**, while everyone looks at their phone (`HostStage.fillSilence`; nothing in a stage's last 10 s):

| Category | When | Screen |
|---|---|---|
| `town_writing` | 14 s in, then every 24 s | Turing Town Writing |
| `town_lineup` | 13 s in, then every 22 s. Never hints at which cards, or how many, are the AI's | Turing Town Lineup |
| `witty_writing` | 22 s in (14 s in the Last Bit) | Witty Bits Writing |
| `matchup_vote` | 9 s in, half the time | Witty Bits Matchup |
| `pick_categories` | 6 s in | Shout Out Categories |
| `warming_up` | 1.5 s after a game's opening, if its content is still being written | every game's Tutorial (`HostTutorial`) |

Shout Out's Question and Buzzed screens say nothing of their own: a gag there would cover a question or a buzz.

A gag is picked from what the screen already shows (public results only, so the Turing Town pools wait for Results,
where every role is public).

## Where things are

| What | Where |
|---|---|
| Clips | `game/public/audio/<game>/narration/<key>.mp3` (the night's goodbyes sit with Turing Town's lines, its lobby and start gags in `game-night/`) |
| The generator, its voice settings and the transcript each clip was made from | `tools/Narration/` (`voice.json`, `generated.json`; see its README) |
| The list (key, category, file, title, transcript, duration) | Each game's lines in `game/src/minigames/<game>/data/narration.json`, the night's goodbyes and lobby and start gags in `game/src/narration/manifest.json`; all embedded by the server too, and a key used twice stops it |
| Client lookup | `game/src/narration/registry.js` |
| Playback queue, timeouts, de-duplication | `game/src/core/narration/service.js` |
| Phaser wiring and ducking | `game/src/core/narration/index.js` |
| Which line goes with which server state | `game/src/core/narration/scopes.js`, with Turing Town's own rule (`narrationScope`, `endingKey`) in `game/src/minigames/turing-town/narration.js` |
| The cues | `game/src/minigames/<game>/data/cues.js` |

## Sequence

```mermaid
flowchart TD
    H[tt_hook] --> W[tt_cue_write] --> P[tt_cue_tap] --> S[tt_cue_speed] --> D[tt_cue_double] --> L[tt_cue_last]
    L --> E{The accused card}
    E -->|an AI's| HW[humans_win]
    E -->|a human's| BW[bots_win]
    E -->|none| NV[no_verdict]
    HW & BW & NV --> R[a gag at Results] --> G[goodbye_thanks] --> X[one random goodbye line]
```

| Lines | Played on |
|---|---|
| the ending line | the final `Reveal` |
| goodbye lines | the night's `Finale` |
| `tt_hook`, `wb_welcome`, `so_hook` | the one step of each game's Tutorial stage (`data/tutorial.js`) |
| `tt_cue_*`, `wb_cue_*`, `so_cue_*`, `night_cue_*` | the cues (see "Cues" below) |
| `join_*` | the TV lobby, when someone joins (at most one every 7 s; only people are in the lobby, so it says nothing about bots) |
| `wait_*` | the TV lobby, 15 s after it opens and then every 30-45 s of quiet |
| `ready_*` | the TV lobby, when everyone has just readied up and Start can be pressed |
| `start_*` | Planning, as the night begins |
| `wb_end_*`, `so_end_*`, `cc_end_*` | each game's final scores (Turing Town has its ending lines instead) |
| `board_*` | the Scoreboard between two games |
| `so_nobody_*` | Shout Out's answer, when nobody buzzed at all |
| `wb_hurry_*` | Witty Bits' writing, 20 s before the time runs out (the stage ends early once everyone has written) |

## Cues

The games teach by playing: a one-line opening, then each rule as a **cue** at the moment it first matters
(`HostStage.teach`, data in each `minigames/<id>/data/cues.js`, rules in `core/cues.js`).

- One rule per cue, verb first, twelve words and 4 s at most. Nothing about points before the first points are shown.
- The words sit in the TV's header for the whole screen, so they cover nothing and need no caption. The voice says
  exactly those words once a night (`nightCues`, kept in `sessionStorage` for a refreshed TV and forgotten in the lobby); after
  that they are only shown.
- Nothing waits for a cue except a gag, for a moment.
- Shout Out's questions are read aloud, so how to buzz is written on the question instead of said.
- A cue comes while it can still be used: Turing Town's scoring by speed is taught over the second Lineup, as the time runs.
- Phones have no cues of their own: each screen's title or status line says what to do.

`game/test/cues.test.js` checks the lengths, and that the voice and the words match.

## Architecture

```mermaid
flowchart LR
    Engine[GameNight and TuringTownEngine] --> Hub[GameHub]
    Hub --> TV[Host session]
    Hub --> Phones[Player phones, captions only]
    TV --> Follow[followNarration: stops stale lines]
    TV --> Screens[Host scenes]
    Screens --> Service[NarrationService]
    Follow --> Service
    Service --> Registry[manifest.json]
    Service --> Sound[Phaser sound]
    Service --> Music[MusicPlayer.duck]
```

## Timing

- A spoken intro step lasts as long as its line plus `AUDIO_MIX.narrationGapMs` (650 ms), and at least
  `AUDIO_MIX.spokenStepMinMs` (3.5 s), so a short line does not flash past. Its `durationMs` is used only when the line
  cannot be played (`TutorialPlayer`). Lines queued back to back (the two goodbyes) get the same 650 ms between them.
- Cues are said over the screen they describe, so they cost no time. `tools/Narration` reports a cue over 4 s.
- Nothing else waits for audio. A missing, blocked (autoplay) or silent line leaves the caption and the usual timing.
- The ending line can outlast the 12 s Reveal; it carries on into Results. Leaving Results, the Finale or the room cuts it.

## Goodbye

The server picks one of eight lines when the Finale starts (`NarrationManifest.PickGoodbye`), never the one the room
heard last time, and sends its key in `FinaleData.goodbye`. The TV says `goodbye_thanks` and then that line; the TV and
phones show both.

## Volume

With music playing, a line waits until the music has dipped (`MusicPlayer.msUntilDucked`, at most `duckDownMs`,
250 ms) and then plays; a run of lines keeps it down, so only the first waits. A track that starts during a line (the
Finale's) starts already low.

The host's volume slider (Phaser's master volume) applies. Music ducks to `AUDIO_MIX.duckFactor` while a line plays.
Pausing the game (ESC on the TV, `core/pause.js`) holds the music, the voices and their timers, and they go on from the same spot.

## Adding or replacing a line

Add the entry to its list, or edit its `transcript`. Then run `npm run generate` in `tools/Narration` (in WSL; see its
README). It regenerates only the lines that are new or changed, fills in `durationMs` and writes a review page to listen
to. Commit the MP3s, the list and `tools/Narration/generated.json` together, then run `npm test` in `game/` and
`dotnet test`. `NarrationTests` fails when a `durationMs` does not match its MP3's real length, or when a transcript
changed after its clip was generated.

## Manual test

Build (`npm run build` in `game/`), `dotnet run`, open the TV and at least two phones, and click on the TV once.

- [ ] The opening line, then each cue once: writing, picking, speed, double points, the last round. Phones stay silent.
- [ ] A second night on the same TV says the cues again; a round that repeats a cue in one night only shows it.
- [ ] In a long Writing, Lineup or vote someone from the town cast speaks up, and the caption covers no card or name.
- [ ] Music dips under each line and comes back; the volume slider affects the voice.
- [ ] Skip from the first phone mid-line: the voice stops.
- [ ] Final reveal: one ending line (try accusing an AI's card, a human's card, and a tie), then a gag at Results.
- [ ] Finale: "Thanks for playing!" then one line that matches the text. Play again: a different line.
- [ ] Return to the lobby mid-line: silence. Start another game without refreshing.
- [ ] Block `localcdn.t3.tigrisfiles.io`: everything still plays.

## Read aloud during a game

Shout Out's questions are read aloud as they go up, when the server has `Speech:Provider=Kokoro` (on in Development;
`None` by default, so tests and CI never load a voice model). The speech service is `npm run serve` in `tools/Narration`:
the same model, voice (the `shout-out` list's) and loudness as the recorded lines. The server asks for each question one
ahead (`ISpeechSynthesizer`, `Services/Speech/`), keeps the clip in memory (`SpeechClips`) and sends its id with the
question (`TriviaQuestionData.speech`, never earlier); the TV plays `/api/speech/<id>` (`playSpeech` in
`core/narration/index.js`; the rules, said once and stopped on leaving, are `LiveSpeech` in `live.js`, tested in
`game/test/live.test.js`).
Buzzing opens `ShoutOut:AfterReadingMs` (400 ms) after the reading ends, within `ReadSeconds` and `MaxReadSeconds`. A clip
not ready `ReadWaitMs` (1.5 s) after its question is due is skipped and the question goes up unread with `ReadSeconds`.

The Witty Bits **narrator** speaks through the same service ([witty-bits.md](witty-bits.md#the-narrator)).

### In production

Off by default: the released image has no voice in it and `Speech:Provider` is `None`, so the words are only shown. The image
can be built **with the voice beside the app** (`--target with-voice` in the `Dockerfile`): the speech service, its packages,
the model and Node, with `Speech__Provider=Kokoro` and `Speech__StartService=true`. The app then starts the service itself
(`SpeechServiceHost`) on `127.0.0.1`, as a child process at low priority and with none of the app's settings or keys, starts
it again when it stops, and stops it on shutdown. If it fails, is slow or is still loading, no clip is sent and the game goes
on with the words. The build says a test line, so an image whose voice cannot speak is never published.

A child process rather than a sidecar container, because one variable turns it on, there is nothing to set up in Azure, and
both always come from the same release.

| Measured (Ryzen 9 6900HS, 2026-12-27) | |
|---|---|
| Memory | about 600 MB once loaded, 1.0 to 1.1 GB at its peak; app and voice together peaked at 1.05 to 1.4 GB in the image |
| Ready after | about 2 s |
| One line (3.5 to 6.6 s of speech) | 2.1 to 3.5 s on 16 cores, 2.5 to 3.9 s on one core. A cloud core is slower; not measured |
| Image | 460 MB without, 1.75 GB with (compressed about 140 MB and 610 MB) |

**To turn it on** (the owner):

1. Check that the App Service plan has room: about 1.1 GB of free memory on top of what the app uses now (a plan with 3.5 GB
   or more in total), and preferably 2 cores.
2. In GitHub: Settings → Secrets and variables → Actions → **Variables** → New **repository** variable `SPEECH_VOICE` =
   `true`. (A repository variable: the publish job does not run in the `production` environment, so it cannot see one set there.)
3. Publish the next release as usual ([RELEASING.md](RELEASING.md)). The first start takes longer, for the bigger image.
4. Start a night with Shout Out: the questions are read aloud. The app's log says "The speech service was started".

**To turn it off** at once, without a release: the App Service setting `Speech__Provider` = `None` (the app restarts; the
service is then not started). To go back to the small image, delete the variable and publish a release.

If lines are often only shown, the log says why ("A line could not be read aloud: not ready after ..."): a bigger plan, or a
higher `ShoutOut__ReadWaitMs` and `WittyBits__NarratorSpeechWaitMs`. Azure Speech stays the fallback plan.
