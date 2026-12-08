import assert from 'node:assert/strict';
import {test} from 'node:test';
import {createHostSeatStore, HOST_SEAT_KEY} from '../src/core/hostSeat.js';

const memory = () => {
    const items = new Map();
    return {
        items,
        getItem: key => items.get(key) ?? null,
        setItem: (key, value) => items.set(key, String(value)),
        removeItem: key => items.delete(key),
    };
};
const room = {roomCode: 'ABCD-EFGH', hostToken: 'secret'};

test('the TV room is kept for this tab and read back', () => {
    const session = memory();
    const store = createHostSeatStore({session});
    assert.equal(store.load(), null);
    store.save(room);
    assert.deepEqual(store.load(), room);
    assert.ok(session.items.has(HOST_SEAT_KEY));
});

test('clearing another room leaves this one; clearing this one forgets it', () => {
    const store = createHostSeatStore({session: memory()});
    store.save(room);
    assert.equal(store.clear({roomCode: 'WXYZ-1234', hostToken: 'other'}), false);
    assert.deepEqual(store.load(), room);
    assert.equal(store.clear(room), true);
    assert.equal(store.load(), null);
});

test('bad JSON, a missing field and a throwing storage read as nothing', () => {
    const session = memory();
    const store = createHostSeatStore({session});
    session.setItem(HOST_SEAT_KEY, '{not json');
    assert.equal(store.load(), null);
    session.setItem(HOST_SEAT_KEY, JSON.stringify({roomCode: 'ABCD'}));
    assert.equal(store.load(), null);
    const broken = createHostSeatStore({session: {getItem: () => { throw new Error('no'); }, setItem: () => { throw new Error('no'); }}});
    assert.equal(broken.load(), null);
    broken.save(room);
});
