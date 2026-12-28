// The shared soundtrack (written for Turing Town, used by every game and the night): which file each track key is, and
// the tables each game's music.js uses to say which track goes with each of its stages. Plain data, so `npm test`
// loads it without Phaser; core/music.js plays and loads the tracks.

/** Audio key -> file (under public/audio), whether it loops, and its level under the master volume. */
export const TRACKS = {
    tt_music_lobby: {file: 'turing-town/music/turingtown_lobby.mp3', loop: true, volume: 0.30},
    tt_music_questionnaire: {file: 'turing-town/music/turingtown_questionnaire.mp3', loop: true, volume: 0.22},
    tt_music_chat: {file: 'turing-town/music/turingtown_chat.mp3', loop: true, volume: 0.18},
    // Made by tools/Music at a lower level than the rest, so it is turned up to match them.
    music_between: {file: 'shared/music/between_games.mp3', loop: true, volume: 0.41},
    tt_music_victory: {file: 'turing-town/music/turingtown_victory.mp3', loop: false, volume: 0.45},
    tt_music_defeat: {file: 'turing-town/music/turingtown_defeat.mp3', loop: false, volume: 0.40},
};

/** The shared tracks by what they are for, so a game's music.js names a track and never an audio key. */
export const TRACK = {
    lobby: 'tt_music_lobby',
    questions: 'tt_music_questionnaire',
    chat: 'tt_music_chat',
    /** A game is over and the next one is not on yet. */
    between: 'music_between',
    /** How the night ended: the Finale only. */
    victory: 'tt_music_victory',
    defeat: 'tt_music_defeat',
};

/**
 * A game's trackFor from a table: stage name -> a TRACK value, or a function of the state that returns one (or null).
 * A stage missing from the table is silent.
 */
export function stageTracks(table) {
    return state => {
        const track = Object.hasOwn(table, state?.stage ?? '') ? table[state.stage] : null;
        return (typeof track === 'function' ? track(state) : track) ?? null;
    };
}
