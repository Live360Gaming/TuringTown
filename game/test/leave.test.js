import assert from 'node:assert/strict';
import {test} from 'node:test';
import {leaveSession} from '../src/core/leave.js';

const harness = ({joined = true, reply = Promise.resolve()} = {}) => {
    const log = [];
    const saved = {current: 'old'};
    const session = {role: 'player', joined, seat: 'old'};
    const deps = {
        stopReconnecting: () => log.push('stop'),
        invoke: (s, method) => { log.push(method); return reply; },
        close: () => log.push('close'),
        // Compare-and-clear: only the seat this session owns.
        clear: s => { if (saved.current === s.seat) saved.current = null; log.push('clear'); },
        toMenu: () => log.push('menu'),
        wait: () => new Promise(() => {}),
    };
    return {log, saved, session, deps};
};

test('pressing Quit twice leaves once', async () => {
    const {log, session, deps} = harness();
    const a = leaveSession(session, deps);
    const b = leaveSession(session, deps);
    assert.equal(a, b);
    await a;
    assert.deepEqual(log, ['stop', 'LeaveRoom', 'close', 'clear', 'menu']);
});

test('leaving an old game keeps the seat of a newer one', async () => {
    const {saved, session, deps} = harness();
    saved.current = 'new';
    await leaveSession(session, deps);
    assert.equal(saved.current, 'new');
});

test('a dead connection does not keep the player waiting, and nothing is sent while reconnecting', async () => {
    const slow = harness({reply: new Promise(() => {})});
    slow.deps.wait = () => Promise.resolve();
    await leaveSession(slow.session, slow.deps);
    assert.deepEqual(slow.log, ['stop', 'LeaveRoom', 'close', 'clear', 'menu']);

    const down = harness({joined: false});
    await leaveSession(down.session, down.deps);
    assert.deepEqual(down.log, ['stop', 'close', 'clear', 'menu']);
});

test('with no session it just goes back to the menu', async () => {
    const {log, deps} = harness();
    await leaveSession(null, deps);
    assert.deepEqual(log, ['menu']);
});
