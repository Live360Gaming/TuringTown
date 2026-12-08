import assert from 'node:assert/strict';
import {test} from 'node:test';
import {createReconnector, RETRY_DELAYS_MS} from '../src/core/reconnect.js';

// Timers the test fires by hand.
const fakeTimers = () => {
    const pending = new Map();
    let next = 1;
    return {
        pending,
        setTimer: (fn, ms) => { const id = next++; pending.set(id, {fn, ms}); return id; },
        clearTimer: id => pending.delete(id),
        fire() {
            const [[id, {fn}]] = pending;
            pending.delete(id);
            return fn();
        },
    };
};
const flush = () => new Promise(resolve => setImmediate(resolve));

test('competing triggers make one attempt at a time', async () => {
    const timers = fakeTimers();
    let calls = 0;
    let finish;
    const r = createReconnector({attempt: () => { calls++; return new Promise(res => { finish = res; }); }, ...timers});
    r.request();
    assert.equal(timers.pending.size, 1);
    // A second trigger while the first waits runs it now, instead of waiting twice.
    r.request();
    assert.equal(timers.pending.size, 0);
    r.request();
    r.request();
    assert.equal(calls, 1);
    assert.equal(r.state, 'running');
    finish();
    await flush();
    assert.equal(r.state, 'idle');
    assert.equal(calls, 1);
});

test('only a finished attempt counts as restored', async () => {
    const timers = fakeTimers();
    const statuses = [];
    let finish;
    const r = createReconnector({attempt: () => new Promise(res => { finish = res; }), onStatus: s => statuses.push(s), ...timers});
    r.request();
    timers.fire();
    await flush();
    assert.deepEqual(statuses, ['connecting']);
    finish();
    await flush();
    assert.deepEqual(statuses, ['connecting', 'connected']);
});

test('a passing error is retried with growing waits, and the network coming back retries at once', async () => {
    const timers = fakeTimers();
    let calls = 0;
    const r = createReconnector({attempt: async () => { calls++; throw new Error('offline'); }, random: () => 0.5, ...timers});
    r.request();
    const waits = [];
    for (let i = 0; i < 6; i++) {
        waits.push([...timers.pending.values()][0].ms);
        await timers.fire();
        await flush();
    }
    assert.deepEqual(waits, [0, 1000, 2000, 5000, 10000, 10000]);
    assert.equal(r.state, 'waiting');
    r.request();
    await flush();
    assert.equal(calls, 7);
    assert.equal(timers.pending.size, 1);
});

test('the jitter stays within thirty percent either way', () => {
    for (const random of [0, 0.999999]) {
        const r = createReconnector({attempt: async () => {}, random: () => random});
        const wait = r.delayFor(10);
        const last = RETRY_DELAYS_MS.at(-1);
        assert.ok(wait >= last * 0.7 && wait <= last * 1.3, `${wait}`);
    }
});

test('a final refusal stops for good and is reported once', async () => {
    const timers = fakeTimers();
    const given = [];
    const r = createReconnector({
        attempt: async () => { throw new Error('Room not found.'); },
        definitive: err => err.message === 'Room not found.',
        onGiveUp: err => given.push(err.message),
        ...timers,
    });
    r.request();
    await timers.fire();
    await flush();
    assert.deepEqual(given, ['Room not found.']);
    assert.equal(r.state, 'stopped');
    r.request();
    assert.equal(timers.pending.size, 0);
});

test('stop cancels a waiting attempt, and an attempt that ends after stop changes nothing', async () => {
    const timers = fakeTimers();
    const statuses = [];
    let finish;
    const r = createReconnector({attempt: () => new Promise(res => { finish = res; }), onStatus: s => statuses.push(s), ...timers});
    r.request();
    r.stop();
    assert.equal(timers.pending.size, 0);

    const r2 = createReconnector({attempt: () => new Promise(res => { finish = res; }), onStatus: s => statuses.push(s), ...timers});
    r2.request();
    timers.fire();
    r2.stop();
    finish();
    await flush();
    assert.deepEqual(statuses, ['connecting']);
    assert.equal(r2.state, 'stopped');
    r2.request();
    assert.equal(timers.pending.size, 0);
});
