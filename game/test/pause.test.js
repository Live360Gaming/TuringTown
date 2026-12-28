import assert from 'node:assert/strict';
import {test} from 'node:test';
import {createPausableTimers} from '../src/core/pausableTimers.js';

/** Timers on a fake clock; `advance(ms)` runs what is due. */
function setup() {
    let time = 0, nextId = 1;
    const due = new Map();
    const timers = createPausableTimers({
        now: () => time,
        setTimer: (fn, ms) => {
            due.set(nextId, {fn, at: time + ms});
            return nextId++;
        },
        clearTimer: id => due.delete(id),
    });
    const advance = ms => {
        time += ms;
        [...due].filter(([, t]) => t.at <= time).forEach(([id, t]) => {
            due.delete(id);
            t.fn();
        });
    };
    return {timers, advance};
}

test('a paused timer keeps the time it had left', () => {
    const {timers, advance} = setup();
    let fired = 0;
    timers.set(() => fired++, 1000);
    advance(400);
    timers.pause();
    advance(60000);
    assert.equal(fired, 0);
    timers.resume();
    advance(599);
    assert.equal(fired, 0);
    advance(1);
    assert.equal(fired, 1);
});

test('a timer set or cleared during a pause follows it', () => {
    const {timers, advance} = setup();
    const fired = [];
    const gone = timers.set(() => fired.push('gone'), 10);
    timers.pause();
    timers.set(() => fired.push('new'), 50);
    timers.clear(gone);
    advance(1000);
    timers.resume();
    advance(50);
    assert.deepEqual(fired, ['new']);
});
