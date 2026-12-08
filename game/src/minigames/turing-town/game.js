import {trackFor} from './music.js';
import {narrationScope} from './narration.js';

// What core needs to know about Turing Town (see minigames/games.js). The scenes are in index.js.
export const GAME = {
    id: 'turing-town',
    trackFor,
    narrationScope,
    // The Results screen shows every role, so the Imposter's card is put away there.
    showsSecret: state => state.stage !== 'Results',
};
