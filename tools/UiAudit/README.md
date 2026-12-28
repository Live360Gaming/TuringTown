# UI audit

A console tool that plays real game nights in real browsers (a TV page and three phone pages) and checks what a
person would see. It drives the game through the UI and through each page's own session, never around it, and it
checks results on both sides: what the page shows and what the server says.

It is a developer tool. It is in `TuringTown.slnx`, so CI builds it. CI runs only `smoke`; run the other modes yourself.

## Prerequisites

- .NET 11 SDK.
- The game and the server built:
  ```sh
  cd game && npm run build && cd ..
  dotnet build TuringTown.csproj -c Release
  dotnet build tools/UiAudit
  ```
- A browser. Either:
  - Playwright's pinned Chromium, for Microsoft.Playwright 1.65.2:
    `pwsh tools/UiAudit/bin/Debug/net11.0/playwright.ps1 install chromium`
  - an installed Edge or Chrome, with `--channel msedge` or `--channel chrome`.

  The tool prints the browser name and version at the start of every run.
- For `background`, a desktop session: the TV runs in a visible (headed) window.

## Run

```sh
dotnet run --project tools/UiAudit -- <mode> --start-server [--channel msedge]
```

`--start-server` starts the built server (`bin/Release/net11.0/TuringTown.dll`) with the audit settings and stops it
when the run ends (`--configuration Debug` starts its Debug build instead). Without it, `--url` points at a server you started yourself. `serve` starts that same server and
nothing else, so you can look around by hand.

| Mode | What it does | Takes |
| --- | --- | --- |
| `capture` | Plays a full night (all three games). It pauses the server at every new stage and confirms the stage. It then shoots the TV at 5 sizes, the leader's phone at 9 sizes, and the other two phones at one size each, plus the keyboard on the typing stages. It confirms the stage again afterwards and always releases the pause. It checks every capture against `coverage.json`, checks reachability, and writes contact sheets. | about 15 min |
| `sizes` | Turing Town alone in the biggest room (4 players and 2 bots, five or six cards) and the smallest (2 players and 2 bots, three or four cards), both at once. It pauses and shoots the Lineup, Reveal and Results listed in `coverage.json`'s `roomSizes`, checks the number of cards, coverage and reachability. | about 7 min |
| `plain` | The same night with no pauses. It records stage timings, console errors and one TV shot per stage. It checks that the TV ended every intro before the server's cap. | about 10 min |
| `scenarios` | Screen lifecycle, reconnect and Saboteur scenarios (see below). | about 15 min |
| `smoke` | One short Turing Town game with a TV and two phones. Every stage's screen must come up on every page, one phone types and taps its way through, and nothing may log an error. CI runs this. | about 2 min |
| `background` | The TV loses focus, sits in a background tab, is minimised, and is hidden for 6 minutes both with sound and silent. | about 25 min |
| `all` | `capture`, `sizes`, `plain` and `scenarios`. | |

The exit code is 0 only when every check passed. `--before <dir>` (with `capture`) also writes side-by-side sheets
against an earlier capture run, to spot layout regressions. `--only <words>` (with `scenarios`) runs only the steps
whose name contains those words, for example `--only saboteur`.

## Output

Everything goes to `tools/UiAudit/out/<mode>/`. Git ignores this folder, so screenshots are never committed.

- `checks.txt`: every check, PASS or FAIL.
- `console-errors.txt`: console errors and unhandled rejections from every page.
- `manifest.json` (`capture`): one entry per screenshot, keyed by game, stage, round, `stageSeq`, occurrence,
  client and viewport, with any reachability problems.
- `missing.txt`, `misses.txt`, `reachability.txt` (`capture`): coverage rows with no capture, stages that could not be
  held for their shots (with the reason), and controls that could not be reached.
- `timings*.txt`: how long each stage lasted.
- `SHEET-*.png` and `compare/`: contact sheets.
- `../server.log`: the server's output when `--start-server` is used.

The tool never writes a player or host token anywhere. Tokens stay in memory and in the throwaway browser profiles.

## Fixed inputs

- Players 0 and 1 play every stage; player 2 stays idle, so stages run their full time.
- Answers include a short one, a long one and a long unbroken word, for wrapping.
- Chat includes an @mention and a 64-letter word.
- In Shout Out, the leader taps the real BUZZ button in every question.

The audit settings make stages short, use scripted bots (no AI calls), turn off the seasonal art (`Season:Mode=Off`),
and shorten the grace periods so the scenarios can watch seats and rooms being cleared. See `AuditServer.Settings` in
`Audit.cs`.

## What the checks mean

**Coverage.** `coverage.json` lists every screen one night must show. A stage that never happened, or that ended
before it could be held, shows up as missing, so a run cannot pass by skipping screens.

**Reachability**, on every phone capture and again with the keyboard up:
- the page never scrolls sideways;
- every DOM control, once scrolled into view, is inside the visible area, is the element under its own centre, and
  does not sit on the pinned action buttons;
- every canvas action button is visible, inside the visible area, and not under a DOM element.

**Gag room**, on every TV capture of a screen that says town-cast gags: the longest gag's caption, drawn where that
screen puts gags (`gagBottom`, see `reserveFooter` in `HostStage`), covers no button. Problems go to `reachability.txt`.

The page hook (`?audit` in the URL sets `window.__ttAudit = {game}`) is how the tool reads scenes, sessions and
button positions.

**Scenarios:**
- A join answered after the player went Back opens no lobby and saves no seat, and the server frees the seat.
- A room created after the TV left is never claimed and goes away. Hosting again gives one live room.
- A refreshed TV goes back into its room.
- Three drops in a row bring the phone back to the same seat each time.
- While offline, a tap fails at once ("Reconnecting...") and the banner shows.
- Quit while reconnecting leaves for good.
- Quit pressed twice leaves once.
- Past the lobby grace, the phone is told its seat is gone.
- A second tab does not take a seat that is playing. Another device does take it, and the first stops without
  taking it back.
- In a game:
  - a submission while offline is refused;
  - an answer sent twice counts once;
  - a refreshed phone that already answered sees "waiting";
  - a minute offline lands on the current stage;
  - closing the page and opening the site again goes back into the game;
  - starting while the hub cannot be reached keeps trying, then joins.
- A phone and the TV that drop in one Lineup and come back in the next show the new round: its prompt and not the old
  one, no pick on the phone, the phone's chat box on the screen, and the chat's line on the TV. Both Lineups are the same
  scene, so its name alone would prove nothing. Screenshots go to `out/scenarios/missed-round/`.
- A stage entered twice in a row shows its second entry: Planning ends on the chosen games on every screen, and each
  Witty Bits result shows its own prompt, also when it follows another with no vote between (only one of a prompt's two
  players answered). Screenshots go to `out/scenarios/repeated-stages/`.
- The Saboteur, with four phones and the setting On:
  - exactly one phone is told, and only it shows the card;
  - dismissed, the card becomes the gold pill, and a refreshed phone is told again;
  - refreshed in Writing and in a Lineup with chat, that phone shows the card on top of the form (nothing else is under
    a finger anywhere on the card), and the form can be used again after "Got it";
  - no state before the Finale names the Saboteur or shows team totals;
  - the Finale unmasks them, and their phone drops the pill there. Screenshots go to `out/scenarios/saboteur/`.

**Background**, read from the server's own stream:
- the game moved on;
- the TV ended every intro before the server's cap;
- sound kept starting while hidden;
- no narration line played twice at once.

Browsers throttle background pages on their own:
- Hidden tabs run timers about once a second.
- Chrome runs them about once a minute in a tab that has been hidden for over 5 minutes and silent for 30 seconds.
- A frozen or discarded tab, or a sleeping computer, runs nothing.

The silent 6-minute run therefore only measures acknowledgements and does not fail on them. In every case the
server's deadlines keep the game moving.

## In CI

The `ci` job runs `smoke` on the build it has just tested, with Playwright's Chromium headless shell. Deploys reuse that
job, so a failing smoke test also stops a release. On a failure the job prints the server's log and the reports.

## Not covered

- Turing Town with 5 players and 2 bots (up to seven cards). The game allows 4 players at most (`max` in
  its `game.json`, built into the server), so raising `Game:MaxPlayers` is not enough. Add the room to `roomSizes` when
  that limit goes up.
- A server restart: rooms live in memory, so a restart ends every game, and the phones are told so.
