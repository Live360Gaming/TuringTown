// What the host picked to play tonight (RoomSettings.games on the server), in words the lobby screens share.

/** The titles of the games the host picked, in order; empty when the AI picks the order. */
export function pickedTitles(room) {
    const byId = new Map((room?.availableGames ?? []).map(game => [game.id, game.title]));
    return (room?.settings?.games ?? []).map(id => byId.get(id) ?? id);
}

/** One line saying what tonight is: the AI's order, the host's order, or one game (and whether the final reveal follows). */
export function lineupLine(room) {
    const titles = pickedTitles(room);
    if (titles.length === 0) return "The AI picks tonight's games.";
    if (titles.length === 1) return room.settings.finalReveal ? `One game: ${titles[0]}, then the final reveal.` : `One game: ${titles[0]}.`;
    return `Tonight: ${titles.join(' \u2192 ')}.`;
}

/**
 * The night's Saboteur setting (RoomSettings.saboteur) in words, or '' when it is off. "On" and "the AI decides" read
 * the same, so no screen says whether there really is one.
 */
export function saboteurLine(room) {
    const mode = room?.settings?.saboteur;
    return mode && mode !== 'Off' ? 'With enough players, a saboteur may be among you.' : '';
}
