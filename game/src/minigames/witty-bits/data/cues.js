// What Witty Bits teaches as it is played (see core/cues.js).
export const CUES = {
    write: {tv: 'Two prompts. Be funny, be quick.', voice: 'wb_cue_write'},
    vote: {tv: 'Vote for the funnier one.', voice: 'wb_cue_vote'},
    double: {tv: 'Double points.', voice: 'wb_cue_double'},
    lastBit: {tv: 'One prompt. Everyone votes.', voice: 'wb_cue_lastbit'},
};

/** The cue over a Writing stage, or null when it brings nothing new. */
export function writingCue({round, lastBit} = {}) {
    if (lastBit) return CUES.lastBit;
    return round === 1 ? CUES.write : round === 2 ? CUES.double : null;
}
