import assert from 'node:assert/strict';
import {test} from 'node:test';
import EventEmitter from 'eventemitter3';
import {beginVisit, guard, STALE} from '../src/core/stage/visit.js';

// A scene that Phaser reuses: the same object and the same `events` on every visit.
const fakeScene = () => {
    const scene = {events: new EventEmitter()};
    scene.start = () => { scene.visit = beginVisit(scene); };
    scene.shutdown = () => scene.events.emit('shutdown');
    return scene;
};

const deferred = () => {
    let resolve, reject;
    const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
    return {promise, resolve, reject};
};

// enter A, start an operation, leave, enter A again, then the operation settles.
async function staleOperation(settle) {
    const scene = fakeScene();
    scene.start();
    const reply = deferred();
    const touched = [];
    const op = (async () => {
        const visit = scene.visit;
        try {
            const value = await guard(visit, reply.promise);
            if (value === STALE) return 'stale';
            touched.push('value');
        } catch {
            if (visit.live) touched.push('error');
        } finally {
            if (visit.live) touched.push('finally');
        }
    })();
    scene.shutdown();
    scene.start();
    scene.status = 'new visit';
    settle(reply);
    const outcome = await op;
    return {scene, touched, outcome};
}

test('a reply that resolves after the screen left and came back touches nothing', async () => {
    const {scene, touched, outcome} = await staleOperation(reply => reply.resolve('ok'));
    assert.equal(outcome, 'stale');
    assert.deepEqual(touched, []);
    assert.equal(scene.visit.live, true);
    assert.equal(scene.status, 'new visit');
});

test('a reply that fails after the screen left and came back reports nothing', async () => {
    const {touched, outcome} = await staleOperation(reply => reply.reject(new Error('boom')));
    assert.equal(outcome, 'stale');
    assert.deepEqual(touched, []);
});

test('a live visit gets the value, or the error', async () => {
    const scene = fakeScene();
    scene.start();
    assert.equal(await guard(scene.visit, Promise.resolve(4)), 4);
    await assert.rejects(guard(scene.visit, Promise.reject(new Error('no'))), /no/);
});

test('every visit has its own token, so the old one stays dead after a restart', () => {
    const scene = fakeScene();
    scene.start();
    const first = scene.visit;
    scene.shutdown();
    scene.start();
    assert.notEqual(scene.visit, first);
    assert.equal(first.live, false);
    assert.equal(scene.visit.live, true);
});

test('a timer callback from an old visit does not run on the new one', () => {
    const scene = fakeScene();
    const timers = [];
    scene.time = {delayedCall: (ms, fn) => timers.push(fn)};
    scene.start();
    const visit = scene.visit;
    let ran = 0;
    scene.time.delayedCall(1000, () => { if (visit.live) ran++; });
    scene.shutdown();
    scene.start();
    timers.forEach(fn => fn());
    assert.equal(ran, 0);
});
