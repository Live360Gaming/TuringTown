import {stageTracks, TRACK} from '../../core/musicTracks.js';

// Which track goes with each Shout Out stage. Shout Out has no music of its own yet, so it uses the shared
// tracks (see core/music.js). Played on the TV only.

/** The track key for a Shout Out state, or null for silence. */
export const trackFor = stageTracks({
    Tutorial: TRACK.lobby,
    Categories: TRACK.lobby,
    Question: TRACK.questions,
    Buzzed: TRACK.questions,
    AnswerReveal: TRACK.questions,
    Results: TRACK.victory,
});
