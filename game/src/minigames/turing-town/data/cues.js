// What Turing Town teaches as it is played (see core/cues.js).
export const CUES = {
    write: {tv: 'Answer on your phone. Keep it short.', voice: 'tt_cue_write'},
    pick: {tv: 'The AI wrote one of these. Tap it.', voice: 'tt_cue_pick'},
    pickTwo: {tv: 'The AI wrote two of these. Tap one.', voice: 'tt_cue_pick_two'},
    bluff: {tv: 'Fool a neighbor and you score too. Go on, lie.', voice: 'tt_cue_bluff'},
    double: {tv: 'Double points.', voice: 'tt_cue_double'},
    last: {tv: 'Last one. Most picks on an AI, and humans win.', voice: 'tt_cue_last'},
};

/**
 * The cue over a Writing stage, or null when it brings nothing new. Bluffing starts with what you write, so it is taught
 * here. The round before the last is the one that doubles (the server's ValueOf).
 */
export function writingCue({round, rounds} = {}) {
    if (round === 1) return CUES.write;
    if (round === rounds) return CUES.last;
    if (round === 2) return CUES.bluff;
    return round === rounds - 1 ? CUES.double : null;
}

/** The cue over a Lineup, or null when it brings nothing new. */
export function lineupCue({round, aiCards} = {}) {
    if (round !== 1) return null;
    return aiCards > 1 ? CUES.pickTwo : CUES.pick;
}
