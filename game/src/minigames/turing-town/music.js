import {stageTracks, TRACK} from '../../core/musicTracks.js';

// Which track goes with each Turing Town stage. The tracks are the shared ones in core/music.js. Played on the TV only.

/**
 * The track for a Turing Town state, or null for silence. The winner comes from the server's results, never the UI.
 * minigames/stageMusic.js picks the right game's trackFor for each state.
 */
export const trackFor = stageTracks({
    Lobby: TRACK.lobby,
    Tutorial: TRACK.lobby,
    Onboarding: TRACK.questions,
    RapidFire: TRACK.questions,
    HotTopic: TRACK.questions,
    Transition: TRACK.chat,
    Discussion: TRACK.chat,
    Voting: TRACK.chat,
    Reveal: TRACK.chat,
    Results: state => ({Humans: TRACK.victory, Bots: TRACK.defeat})[state.data?.winner] ?? null,
});
