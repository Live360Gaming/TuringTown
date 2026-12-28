# Music between games

`node tools/Music/generate.mjs` composes `game/public/audio/shared/music/between_games.mp3`, the loop the TV plays on each
game's results, the Scoreboard and the Highlights. It is original, made from sine waves and noise in code (Node and `ffmpeg`,
nothing else), so there is no licence to track. The tune, the chords and the mix are tables at the top of each section.

- 16 bars at 120 beats a minute, 32 s. Notes and echo wrap round the end, so the loop has no seam.
- It is made at -15 LUFS, quieter than the older tracks (about -12.5), which leaves its peaks room. `TRACKS` in
  `game/src/core/musicTracks.js` plays it louder to match.
- To use a recorded track instead, replace the MP3 (keep the name) and set its `volume` there.
