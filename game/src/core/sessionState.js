// The rules GameSession applies to what the server sends, as plain functions with no Phaser and no connection, so they
// are tested under node (test/sessionState.test.js). GameSession (core/session.js) holds the state and emits the events.

/** Whether `incoming` may replace `current`: a state only ever moves forward (`seq` rises with every publication). */
export function acceptsState(current, incoming) {
    return !current || incoming.seq > current.seq;
}

/** Whether a progress count may be kept: never one for a stage the screen is already past. */
export function acceptsProgress(state, progress) {
    return !!progress && !(state && progress.stageSeq < state.stageSeq);
}

/**
 * What is this player's own, after a join result brought `incoming` (null for nothing) as of stage entry `stageSeq`: a
 * YourTurn for a later stage that overtook the join result stays.
 */
export function newerYours(current, incoming, stageSeq = 0) {
    return current && current.stageSeq > (incoming?.stageSeq ?? stageSeq) ? current : incoming ?? null;
}

/** The lobby lists anonymous seats (no alias); a game lists players. */
export function isLobbyRoster(roster) {
    return roster.length > 0 && roster.every(p => !p.alias);
}

/**
 * This player's own entry after a roster change. In a game the roster has their entry by id; it marks no one as
 * leader (the leader is always human), so the flag they already have stays. In the lobby the roster is anonymous, so
 * only their own seat's flags (found by its lobby key) are taken and the rest of `you` stays.
 */
export function mergeYou(you, youKey, roster) {
    if (!you) return you;
    const own = roster.find(p => p.id === you.id);
    if (own) return {...own, leader: own.leader || !!you.leader};
    const seat = youKey ? roster.find(p => p.id === youKey) : null;
    return seat ? {...you, ready: seat.ready, leader: seat.leader, connected: seat.connected, alive: seat.alive} : you;
}

/** Who dropped, came back, or was cleared between two rosters: [{player, status}]. */
export function presenceChanges(previous, roster) {
    // Between the lobby's anonymous seats and a game's players the ids differ by design: nobody left.
    if (previous.length > 0 && roster.length > 0 && isLobbyRoster(previous) !== isLobbyRoster(roster)) return [];
    const now = new Map(roster.map(p => [p.id, p]));
    const changes = [];
    for (const before of previous) {
        const after = now.get(before.id);
        if (!after) changes.push({player: before, status: 'removed'});
        else if (before.connected && !after.connected) changes.push({player: after, status: 'disconnected'});
        else if (!before.connected && after.connected) changes.push({player: after, status: 'reconnected'});
    }
    return changes;
}

/** The same robot every time for the same player id, spread over `robotKeys`. */
export function robotFor(id, robotKeys) {
    let hash = 0;
    for (const ch of id) hash = (hash * 31 + ch.charCodeAt(0)) >>> 0;
    return robotKeys[hash % robotKeys.length];
}
