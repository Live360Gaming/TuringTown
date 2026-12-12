import {stageTracks, TRACK} from '../../core/musicTracks.js';

// Which track goes with each Witty Bits stage. Witty Bits has no music of its own yet, so it uses the shared
// tracks (see core/music.js). Played on the TV only.

/** The track key for a Witty Bits state, or null for silence. */
export const trackFor = stageTracks({
    Tutorial: TRACK.lobby,
    Writing: TRACK.questions,
    Matchup: TRACK.chat,
    MatchupResult: TRACK.chat,
    Results: TRACK.victory,
});
