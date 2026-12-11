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

    pick(pool) {
        if (pool.length === 0) return null;
        const id = pool.join('|');
        let deck = this.decks.get(id);
        if (!deck || deck.length === 0) {
            deck = [...pool];
            for (let i = deck.length - 1; i > 0; i--) {
                const j = Math.floor(this.random() * (i + 1));
                [deck[i], deck[j]] = [deck[j], deck[i]];
            }
            // A fresh deck never starts with the line just said.
            if (deck.length > 1 && deck.at(-1) === this.last) deck.unshift(deck.pop());
            this.decks.set(id, deck);
        }
        this.last = deck.pop();
        return this.last;
    }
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
