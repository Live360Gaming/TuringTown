import {trackFor} from './music.js';

// The night's own screens, for core (see minigames/games.js). The scenes are in index.js.
export const GAME = {
    id: 'game-night',
    trackFor,
    // The Saboteur's card shows all night, in every game; the Finale names them, so it is put away there.
    showsSecret: state => !(state.gameId === 'game-night' && state.stage === 'Finale'),
};
