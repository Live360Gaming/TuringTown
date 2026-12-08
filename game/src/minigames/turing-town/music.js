import {LOBBY_TRACK} from '../../core/music.js';

// Which track goes with each Turing Town stage. The tracks are the shared ones in core/music.js. Played on the TV only.

/**
 * The track for a Turing Town state, or null for silence. The winner comes from the server's results, never the UI.
 * minigames/stageMusic.js picks the right game's trackFor for each state.
 */
export function trackFor(state) {
    switch (state?.stage) {
        case 'Lobby':
        case 'Tutorial':
            return LOBBY_TRACK;
        case 'Onboarding':
        case 'RapidFire':
        case 'HotTopic':
            return 'tt_music_questionnaire';
        case 'Transition':
        case 'Discussion':
        case 'Voting':
        case 'Reveal':
            return 'tt_music_chat';
        case 'Results': {
            const winner = state.data?.winner;
            if (winner === 'Humans') return 'tt_music_victory';
            if (winner === 'Bots') return 'tt_music_defeat';
            return null;
        }
        default:
            return null;
    }
}
