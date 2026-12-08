/**
 * A player's seat, remembered on this device so a refresh, a closed tab or a dropped connection gets back into the
 * same game: {roomCode, playerId, playerToken, savedAt, lastActiveAt, tabId, tabSeenAt}.
 *
 * The token is a secret: it is never logged, and nothing writes these values anywhere else.
 *  - Kept in localStorage, so it survives closing the tab. It expires `TTL_MS` after the seat was last in use;
 *    `touch()` renews it while the game is on, so a long game never expires.
 *  - `tabId` names the tab that holds the seat (each tab keeps its own id in sessionStorage) and `tabSeenAt` when it
 *    last said so, so a second tab does not take the seat over on its own while the first is still playing (see
 *    `ownedElsewhere`). A tab that closes lets go at once (`letGo`), so opening the site again gets straight back in.
 *  - `clear(expected)` removes it only if it still belongs to `expected`: closing an old game never removes the seat
 *    of a newer one.
 *  - The old sessionStorage entry (before this) is moved over once.
 *  - A seat the player quit during a game is kept apart (`keepLeft`): the server keeps it (they are only away), so
 *    joining that room again goes back into it (`left`), but the site never reopens it by itself.
 * Storage can be missing or throw (private windows); everything then quietly does nothing.
 */
export const CREDENTIALS_KEY = 'turingtown.player';
export const LEFT_KEY = 'turingtown.left';
const TAB_KEY = 'turingtown.tab';
export const TTL_MS = 12 * 60 * 60 * 1000;
/** A seat whose tab has not checked in for this long is free for another tab on this device. */
export const ACTIVE_MS = 45 * 1000;

export function createCredentialStore({local, session, now = () => Date.now(), newId = () => Math.random().toString(36).slice(2)} = {}) {
    const read = (storage, key) => {
        try {
            return storage?.getItem(key) ?? null;
        } catch {
            return null;
        }
    };
    const write = (storage, key, value) => {
        try {
            if (value == null) storage?.removeItem(key);
            else storage?.setItem(key, value);
        } catch {
            // No storage: rejoining is simply off.
        }
    };
    const parse = raw => {
        try {
            const value = raw ? JSON.parse(raw) : null;
            return value && typeof value.roomCode === 'string' && typeof value.playerId === 'string'
                && typeof value.playerToken === 'string' ? value : null;
        } catch {
            return null;
        }
    };
    const same = (a, b) => !!a && !!b && a.roomCode === b.roomCode && a.playerId === b.playerId && a.playerToken === b.playerToken;
    // Room codes as typed: any case, with or without the dash.
    const sameRoom = (a, b) => String(a).replace(/[^a-z0-9]/gi, '').toUpperCase() === String(b).replace(/[^a-z0-9]/gi, '').toUpperCase();

    function tabId() {
        let id = read(session, TAB_KEY);
        if (!id) {
            id = newId();
            write(session, TAB_KEY, id);
        }
        return id;
    }

    function migrate() {
        const old = parse(read(session, CREDENTIALS_KEY));
        if (!old) return;
        write(session, CREDENTIALS_KEY, null);
        if (!parse(read(local, CREDENTIALS_KEY))) save(old);
    }

    function load() {
        migrate();
        const value = parse(read(local, CREDENTIALS_KEY));
        if (!value) return null;
        if (!(now() - (value.lastActiveAt ?? value.savedAt ?? 0) < TTL_MS)) {
            write(local, CREDENTIALS_KEY, null);
            return null;
        }
        return value;
    }

    /** Saves the seat this device plays. It replaces any seat quit earlier (see `keepLeft`). */
    function save({roomCode, playerId, playerToken}) {
        const at = now();
        write(local, LEFT_KEY, null);
        write(local, CREDENTIALS_KEY, JSON.stringify({roomCode, playerId, playerToken, savedAt: at, lastActiveAt: at, tabId: tabId(), tabSeenAt: at}));
    }

    /** Marks the seat as in use by this tab (call while joined). Does nothing if the seat is no longer `expected`. */
    function touch(expected) {
        const value = parse(read(local, CREDENTIALS_KEY));
        if (!same(value, expected)) return;
        const at = now();
        write(local, CREDENTIALS_KEY, JSON.stringify({...value, lastActiveAt: at, tabId: tabId(), tabSeenAt: at}));
    }

    /** This tab is closing: the seat is free for the next tab at once (it is still kept for rejoining). */
    function letGo(expected) {
        const value = parse(read(local, CREDENTIALS_KEY));
        if (!same(value, expected) || value.tabId !== tabId()) return;
        write(local, CREDENTIALS_KEY, JSON.stringify({...value, tabSeenAt: 0}));
    }

    /** True when another tab on this device is playing this seat right now. */
    function ownedElsewhere(value) {
        return !!value && value.tabId !== tabId() && now() - (value.tabSeenAt ?? 0) < ACTIVE_MS;
    }

    function clear(expected) {
        const value = parse(read(local, CREDENTIALS_KEY));
        if (expected && !same(value, expected)) return false;
        write(local, CREDENTIALS_KEY, null);
        return true;
    }

    /** The player quit this seat during a game: keep it so joining that room again goes back into it. */
    function keepLeft({roomCode, playerId, playerToken}) {
        write(local, LEFT_KEY, JSON.stringify({roomCode, playerId, playerToken, savedAt: now()}));
    }

    /** The seat quit during a game, in `roomCode` if given (as typed), unless it has expired. */
    function left(roomCode = null) {
        const value = parse(read(local, LEFT_KEY));
        if (!value) return null;
        if (!(now() - (value.savedAt ?? 0) < TTL_MS)) {
            write(local, LEFT_KEY, null);
            return null;
        }
        return roomCode == null || sameRoom(value.roomCode, roomCode) ? value : null;
    }

    /** Forgets the seat quit in `roomCode` (as typed), for instance because that room is gone. */
    function forgetLeft(roomCode) {
        if (left(roomCode)) write(local, LEFT_KEY, null);
    }

    return {load, save, touch, letGo, clear, ownedElsewhere, same, keepLeft, left, forgetLeft};
}

const browserStorage = name => {
    try {
        return globalThis[name] ?? null;
    } catch {
        return null;
    }
};

/** The store for this browser. */
export const credentials = createCredentialStore({local: browserStorage('localStorage'), session: browserStorage('sessionStorage')});
