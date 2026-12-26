import {TuringTownHostTutorial} from './scenes/host/Tutorial.js';
import {TuringTownHostWriting} from './scenes/host/Writing.js';
import {TuringTownHostLineup} from './scenes/host/Lineup.js';
import {TuringTownHostReveal} from './scenes/host/Reveal.js';
import {TuringTownHostResults} from './scenes/host/Results.js';
import {TuringTownPlayerTutorial} from './scenes/player/Tutorial.js';
import {TuringTownPlayerWriting} from './scenes/player/Writing.js';
import {TuringTownPlayerLineup} from './scenes/player/Lineup.js';
import {TuringTownPlayerReveal} from './scenes/player/Reveal.js';
import {TuringTownPlayerResults} from './scenes/player/Results.js';

// Every scene of the game. Their keys follow `<GameId><Role><Stage>` (see core/director.js), which is how the
// director finds the screen for each stage the server announces. main.js finds this list by folder and spreads it into
// the Phaser config.
export const SCENES = [
    TuringTownHostTutorial,
    TuringTownHostWriting,
    TuringTownHostLineup,
    TuringTownHostReveal,
    TuringTownHostResults,
    TuringTownPlayerTutorial,
    TuringTownPlayerWriting,
    TuringTownPlayerLineup,
    TuringTownPlayerReveal,
    TuringTownPlayerResults,
];
