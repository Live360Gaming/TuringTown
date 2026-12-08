// Which track goes with each Close Call stage. Close Call has no music of its own, so it uses the shared tracks (see
// core/music.js). Played on the TV only.

/** The track key for a Close Call state, or null for silence. */
export function trackFor(state) {
    switch (state?.stage) {
        case 'Guess':
        case 'Spread':
            return 'tt_music_questionnaire';
        case 'Podium':
            return 'tt_music_victory';
        default:
            return null;
    }
}
