// The gags the town cast says on the TV between the real lines: in the lobby while people join and wait, when the game
// starts and when each game ends. Pure (the clock, the dice and the voice are passed in), so it is tested on its own
// (game/test/banter.test.js). A gag never cuts in: `say` is NarrationService.sayIfQuiet.

/** Draws lines from pools like a shuffled deck: none comes again until the whole pool has been said. */
export class GagPicker {
    constructor(random = Math.random) {
        this.random = random;
        this.decks = new Map();
        this.last = null;
    }

    /** The next line of `pool`, among those that `fits` allows, or null when none does. */
    pick(pool, fits = () => true) {
        if (!pool.some(fits)) return null;
        const id = pool.join('|');
        let deck = this.decks.get(id);
        if (!deck || !deck.some(fits)) {
            deck = [...pool];
            for (let i = deck.length - 1; i > 0; i--) {
                const j = Math.floor(this.random() * (i + 1));
                [deck[i], deck[j]] = [deck[j], deck[i]];
            }
            this.decks.set(id, deck);
        }
        // From the top. A fresh deck never starts with the line just said, unless it is the only one that fits.
        let at = deck.findLastIndex(key => fits(key) && key !== this.last);
        if (at < 0) at = deck.findLastIndex(fits);
        [this.last] = deck.splice(at, 1);
        return this.last;
    }
}

/** How long a gag waits for another line to end, and how often it looks. Later than that, its moment has passed. */
export const GAG_WAIT = {maxMs: 3000, everyMs: 200};

// The music goes down before a line starts, so a line needs a little more than its own length.
const LEAD_MS = 300;

/** Whether a line of `durationMs` can be said in full before the stage ends (`leftMs`, or null when it has no set end). */
export const fitsIn = (durationMs, leftMs) => leftMs === null || durationMs + LEAD_MS <= leftMs;

/**
 * Says one gag once it is quiet. `deps`: busy() -> bool, pick() -> key or null, say(key), skip(), later(callback, ms),
 * live() -> false once the screen is gone. A gag that has waited `GAG_WAIT.maxMs`, or finds no line that fits, is skipped.
 */
export function sayWhenQuiet({busy, pick, say, skip, later, live}, {maxMs, everyMs} = GAG_WAIT) {
    let waited = 0;
    const attempt = () => {
        if (!live()) return;
        if (busy()) {
            if (waited >= maxMs) return skip();
            waited += everyMs;
            return later(attempt, everyMs);
        }
        // Picked only now, so a gag that is skipped is not used up, and the time left is what it really is.
        const key = pick();
        if (key) say(key);
        else skip();
    };
    attempt();
}

/** How the lobby talks: the first wait gag, then one every so often, and at most one join gag per `joinGapMs`. */
export const LOBBY_TIMING = {firstWaitMs: 15000, waitMs: [30000, 45000], joinGapMs: 7000};

/**
 * The lobby's gags. `joined()` when a player joins, `allReady()` when everyone has just readied up; a wait gag plays on
 * its own when the room has been quiet for a while. `say(key)` speaks (and captions) a line.
 */
export class LobbyBanter {
    /**
     * @param deps {say(key), pools: {join, wait, ready}, setTimeout, clearTimeout, now(), random?, picker?, timing?}
     */
    constructor(deps) {
        this.deps = {random: Math.random, timing: LOBBY_TIMING, ...deps};
        this.picker = this.deps.picker ?? new GagPicker(this.deps.random);
        this.timer = null;
        this.lastJoin = -Infinity;
        this.stopped = true;
    }

    start() {
        this.stopped = false;
        this.schedule(this.deps.timing.firstWaitMs);
    }

    stop() {
        this.stopped = true;
        this.deps.clearTimeout(this.timer);
        this.timer = null;
    }

    joined() {
        if (this.stopped) return;
        const now = this.deps.now();
        if (now - this.lastJoin < this.deps.timing.joinGapMs) return;
        this.lastJoin = now;
        this.say('join');
    }

    allReady() {
        if (!this.stopped) this.say('ready');
    }

    say(pool) {
        const key = this.picker.pick(this.deps.pools[pool] ?? []);
        if (key) this.deps.say(key);
        // Something was just said: the next wait gag counts from now.
        this.schedule(this.nextWaitMs());
    }

    nextWaitMs() {
        const [min, max] = this.deps.timing.waitMs;
        return min + Math.floor(this.deps.random() * (max - min));
    }

    schedule(ms) {
        if (this.stopped) return;
        this.deps.clearTimeout(this.timer);
        this.timer = this.deps.setTimeout(() => {
            this.timer = null;
            this.say('wait');
        }, ms);
    }
}
