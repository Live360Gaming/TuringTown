// The name a player types when they join (shown to the room at the night's Finale only), remembered on this device so the
// next join is filled in. It is kept apart from the seat (core/credentials.js), which it outlives. Storage can be missing
// or throw (private windows); the name is then simply not remembered.
export const NAME_KEY = 'turingtown.name';

/** The longest name the server takes (PlayerName.MaxLength). */
export const NAME_MAX = 20;

const browserStorage = () => {
    try {
        return globalThis.localStorage ?? null;
    } catch {
        return null;
    }
};

export function savedName(storage = browserStorage()) {
    try {
        return (storage?.getItem(NAME_KEY) ?? '').slice(0, NAME_MAX);
    } catch {
        return '';
    }
}

/** Remembers `name`; an empty one forgets it. */
export function saveName(name, storage = browserStorage()) {
    try {
        if (name) storage?.setItem(NAME_KEY, name);
        else storage?.removeItem(NAME_KEY);
    } catch {
        // Not remembered.
    }
}

/** Who was who at the Finale: ["Purple Mango was Sam", ...] for everyone who gave a name, in the order of `roles`. */
export function whoWasWho(roles = [], names = []) {
    const byId = new Map(names.map(({playerId, name}) => [playerId, name]));
    return roles.filter(role => byId.has(role.playerId)).map(role => `${role.alias} was ${byId.get(role.playerId)}`);
}
