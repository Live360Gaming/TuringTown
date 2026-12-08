import {playTrack} from '../core/music.js';
import {gameFor, NIGHT_ID} from './games.js';

// Music that follows the stage, for whichever game the state belongs to. Each game says which track goes with each of
// its stages (its game.js trackFor); the tracks themselves are loaded by the Preloader and Host (core/music.js).

/** The track for a server state, or null for silence. */
export function trackForState(state) {
    return (gameFor(state?.gameId) ?? gameFor(NIGHT_ID)).trackFor(state);
}

/** Music that follows the session's stage. Returns a function that stops following. */
export function followStageMusic(game, session) {
    // The player ignores a request for the track already playing, so this is safe on every state.
    const onState = state => playTrack(game, trackForState(state));
    session.on('state', onState);
    if (session.state) onState(session.state);
    return () => session.off('state', onState);
}
