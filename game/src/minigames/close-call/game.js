import {trackFor} from './music.js';

// What core needs to know about Close Call (see minigames/games.js). The scenes are in index.js. No narration and no
// secret card, so no hooks.
export const GAME = {
    id: 'close-call',
    trackFor,
};
