// Timers that can be held: while paused none fires, and each keeps the time it had left. Pure, so it is tested on its own
// (game/test/pause.test.js).
export function createPausableTimers({
    setTimer = (fn, ms) => setTimeout(fn, ms),
    clearTimer = id => clearTimeout(id),
    now = () => Date.now(),
} = {}) {
    const timers = new Map(); // our id -> {callback, left, started, handle}
    let nextId = 1;
    let paused = false;

    const run = (id, timer) => {
        timer.started = now();
        timer.handle = setTimer(() => {
            timers.delete(id);
            timer.callback();
        }, timer.left);
    };

    return {
        set(callback, ms = 0) {
            const id = nextId++;
            const timer = {callback, left: ms, started: 0, handle: null};
            timers.set(id, timer);
            if (!paused) run(id, timer);
            return id;
        },
        clear(id) {
            const timer = timers.get(id);
            if (!timer) return;
            timers.delete(id);
            clearTimer(timer.handle);
        },
        pause() {
            if (paused) return;
            paused = true;
            timers.forEach(timer => {
                clearTimer(timer.handle);
                timer.left = Math.max(0, timer.left - (now() - timer.started));
            });
        },
        resume() {
            if (!paused) return;
            paused = false;
            timers.forEach((timer, id) => run(id, timer));
        },
    };
}
