import {stageTracks, TRACK} from '../../core/musicTracks.js';

// Which track goes with each Turing Town stage. The tracks are the shared ones in core/music.js. Played on the TV only.

/**
 * The track for a Turing Town state, or null for silence.
 * minigames/stageMusic.js picks the right game's trackFor for each state.
 */
export const trackFor = stageTracks({
    Lobby: TRACK.lobby,
    Tutorial: TRACK.lobby,
    Writing: TRACK.questions,
    Lineup: TRACK.chat,
    Reveal: TRACK.chat,
    Results: TRACK.between,
});
