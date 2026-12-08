/**
 * Brings a dropped connection back: one attempt at a time, with growing, jittered waits between failures, until it
 * succeeds, is stopped, or the server refuses for good. It knows nothing about SignalR; `attempt` does the work
 * (start the connection, join the room, apply the result) and resolves only once the session is restored.
 *
 *  - `request()` asks for an attempt. While one is running it does nothing; while one is waiting it runs it now (the
 *    network came back, or the page was shown again).
 *  - `definitive(err)` says an error is final ("Room not found."): the reconnector stops and calls `onGiveUp(err)`.
 *    Any other error (no network, a timeout, a server that is restarting) is retried.
 *  - `stop()` cancels everything; nothing runs after it.
 */
export const RETRY_DELAYS_MS = [0, 1000, 2000, 5000, 10000];
export const JITTER = 0.3;

export function createReconnector({
    attempt,
    definitive = () => false,
    onStatus = () => {},
    onGiveUp = () => {},
    delays = RETRY_DELAYS_MS,
    jitter = JITTER,
    random = Math.random,
    setTimer = (fn, ms) => setTimeout(fn, ms),
    clearTimer = id => clearTimeout(id),
} = {}) {
    let state = 'idle'; // idle | waiting | running | stopped
    let failures = 0;
    let timer = null;

    // The wait before the next attempt: the last delay repeats, each spread by up to ±jitter.
    const delayFor = n => {
        const base = delays[Math.min(n, delays.length - 1)];
        return Math.max(0, Math.round(base * (1 + (random() * 2 - 1) * jitter)));
    };

    const schedule = () => {
        state = 'waiting';
        timer = setTimer(run, delayFor(failures));
    };

    async function run() {
        if (state === 'stopped') return;
        timer = null;
        state = 'running';
        onStatus('connecting');
        try {
            await attempt();
        } catch (err) {
            if (state === 'stopped') return;
            if (definitive(err)) {
                stop();
                onGiveUp(err);
                return;
            }
            failures++;
            onStatus('retrying', err);
            schedule();
            return;
        }
        if (state === 'stopped') return;
        state = 'idle';
        failures = 0;
        onStatus('connected');
    }

    function request() {
        if (state === 'stopped' || state === 'running') return;
        if (state === 'waiting') {
            clearTimer(timer);
            timer = null;
            run();
            return;
        }
        schedule();
    }

    function stop() {
        if (timer !== null) clearTimer(timer);
        timer = null;
        state = 'stopped';
    }

    return {
        request,
        stop,
        get state() { return state; },
        get failures() { return failures; },
        delayFor,
    };
}
