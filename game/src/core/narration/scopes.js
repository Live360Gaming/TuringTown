// Which recorded line goes with what the server says, and how long a line stays relevant.

/**
 * Lines belong to a part of the game; moving to another part stops them. By default a part is a stage and round; a game
 * can say otherwise with its `narrationScope` (see minigames/games.js), given here as `gameScope`, so that a line runs
 * on across stages that belong together.
 */
export function scopeFor(state, gameScope) {
    if (!state || state.stage === 'Lobby' || state.stage === 'Planning') return 'lobby';
    if (state.stage === 'Tutorial') return 'tutorial';
    const own = gameScope?.(state);
    if (own) return own;
    if (state.stage === 'Finale') return 'finale';
    return `${state.stage}:${state.round}`;
}

/** One saying of a line over a screen: a re-render or a repeated state of the same round does not say it again. */
export const speechOccurrence = (key, round) => `${key}:${round}`;
