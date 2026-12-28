import {stageTracks, TRACK} from '../../core/musicTracks.js';

// Which track goes with each of the game night's own stages (the shared tracks in core/music.js). Played on the TV only.

/** The track key for a game-night state, or null for silence. */
export const trackFor = stageTracks({
    Lobby: TRACK.lobby,
    Planning: TRACK.lobby,
    Scoreboard: TRACK.between,
    Highlights: TRACK.between,
    // The tracks are written from the humans' side.
    Finale: state => (state.data?.winner === 'AI' ? TRACK.defeat : TRACK.victory),
});
