// What Turing Town teaches as it is played (see core/cues.js).
export const CUES = {
    write: {tv: 'Answer on your phone. Keep it short.', voice: 'tt_cue_write'},
    tap: {tv: 'One or two are the AI\'s. Tap them, then lock in.', voice: 'tt_cue_tap'},
    speed: {tv: 'Lock in sooner, score more. Wrong taps cost you.', voice: 'tt_cue_speed'},
    double: {tv: 'Double points.', voice: 'tt_cue_double'},
    last: {tv: 'Last one. Most picks on an AI, and humans win.', voice: 'tt_cue_last'},
};

/**
 * The cue over a Writing stage, or null when it brings nothing new. The round before the last is the one that doubles (the server's ValueOf).
 */
export function writingCue({round, rounds} = {}) {
    if (round === 1) return CUES.write;
    if (round === rounds) return CUES.last;
    return round === rounds - 1 ? CUES.double : null;
}

/** The cue over a Lineup, or null when it brings nothing new: what to do first, then what the clock does. */
export const lineupCue = ({round} = {}) => round === 1 ? CUES.tap : round === 2 ? CUES.speed : null;
