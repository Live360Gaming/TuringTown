/**
 * The TV's room, remembered by this tab only (sessionStorage), so a refreshed TV goes back into its room instead of
 * leaving it with nobody to host it: {roomCode, hostToken}.
 *
 * The host token is a secret: it is never logged, and nothing writes it anywhere else. A new tab, or the TV quitting,
 * starts over; `clear(expected)` removes it only if it is still that room's. Storage can be missing or throw (private
 * windows); everything then quietly does nothing.
 */
export const HOST_SEAT_KEY = 'turingtown.host';

export function createHostSeatStore({session} = {}) {
    const read = () => {
        try {
            const value = JSON.parse(session?.getItem(HOST_SEAT_KEY) ?? 'null');
            return value && typeof value.roomCode === 'string' && typeof value.hostToken === 'string' ? value : null;
        } catch {
            return null;
        }
    };
    const write = value => {
        try {
            if (value == null) session?.removeItem(HOST_SEAT_KEY);
            else session?.setItem(HOST_SEAT_KEY, JSON.stringify(value));
        } catch {
            // No storage: a refreshed TV starts a new room, as before.
        }
    };

    return {
        load: read,
        save: ({roomCode, hostToken}) => write({roomCode, hostToken}),
        /** Forgets the room, only if it is still `expected` (when given). */
        clear(expected = null) {
            const value = read();
            if (expected && !(value && value.roomCode === expected.roomCode && value.hostToken === expected.hostToken)) return false;
            write(null);
            return true;
        },
    };
}

const tabStorage = () => {
    try {
        return globalThis.sessionStorage ?? null;
    } catch {
        return null;
    }
};

/** The store for this tab. */
export const hostSeat = createHostSeatStore({session: tabStorage()});
