import {GameNightHostPlanning} from './scenes/host/Planning.js';
import {GameNightHostScoreboard} from './scenes/host/Scoreboard.js';
import {GameNightHostHighlights} from './scenes/host/Highlights.js';
import {GameNightHostFinale} from './scenes/host/Finale.js';
import {GameNightPlayerFinale, GameNightPlayerHighlights, GameNightPlayerPlanning, GameNightPlayerScoreboard} from './scenes/player/screens.js';

// The game night's own screens: Planning (the AI picks the games), the Scoreboard between games, the Highlights and the
// Finale.
// Their keys follow `<GameId><Role><Stage>` with the game id `game-night` (see core/director.js).
export const SCENES = [
    GameNightHostPlanning,
    GameNightHostScoreboard,
    GameNightHostHighlights,
    GameNightHostFinale,
    GameNightPlayerPlanning,
    GameNightPlayerScoreboard,
    GameNightPlayerHighlights,
    GameNightPlayerFinale,
];
