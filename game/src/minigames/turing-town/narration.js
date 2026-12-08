// Turing Town's narration rules: which part of the game a line belongs to, and which ending lines the result picks.
// Pure, so game/test can check it.

/**
 * The part of Turing Town a line belongs to (see core/narration/scopes.js), or null for the default. The verdict's
 * ending line runs on from the final Reveal into the Results, where the hot seat truth follows it, so those share a part.
 */
export function narrationScope(state) {
    if (state.stage === 'Transition') return `transition:${state.round}:${state.data?.beat}`;
    if (state.stage === 'Results' || (state.stage === 'Reveal' && state.data?.final)) return 'ending';
    return null;
}

/** The one ending line for the final Reveal's result, as the server reported it. */
export function endingKey({eliminated, wasBot} = {}) {
    if (!eliminated) return 'no_verdict';
    return wasBot ? 'humans_win' : 'bots_win';
}

/** The hot seat truth line, or null when there was no hot seat answer. */
export function truthKey(wasTheirs) {
    if (wasTheirs === true) return 'truth_theirs';
    if (wasTheirs === false) return 'truth_not_theirs';
    return null;
}
