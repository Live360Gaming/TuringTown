// Turing Town's narration rules: which part of the game a line belongs to, and which ending line the result picks.
// Pure, so game/test can check it.

/**
 * The part of Turing Town a line belongs to (see core/narration/scopes.js), or null for the default. The ending line can
 * run on from the last Reveal into the Results, so those share a part.
 */
export function narrationScope(state) {
    return state.stage === 'Results' || (state.stage === 'Reveal' && state.data?.final) ? 'ending' : null;
}

/** The one ending line for the last Reveal: whose card the town accused, as the server reported it. */
export function endingKey({accused, cards = []} = {}) {
    if (accused == null) return 'no_verdict';
    return cards.find(card => card.id === accused)?.wasAi ? 'humans_win' : 'bots_win';
}
