import {CloseCallHostGuess} from './scenes/host/Guess.js';
import {CloseCallHostSpread} from './scenes/host/Spread.js';
import {CloseCallHostPodium} from './scenes/host/Podium.js';
import {CloseCallPlayerGuess} from './scenes/player/Guess.js';
import {CloseCallPlayerPodium, CloseCallPlayerSpread} from './scenes/player/screens.js';

// Every Close Call scene. Their keys follow `<GameId><Role><Stage>` (see core/director.js); main.js finds this list by
// folder and spreads it into the Phaser config.
export const SCENES = [
    CloseCallHostGuess,
    CloseCallHostSpread,
    CloseCallHostPodium,
    CloseCallPlayerGuess,
    CloseCallPlayerSpread,
    CloseCallPlayerPodium,
];
