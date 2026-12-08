import assert from 'node:assert/strict';
import {test} from 'node:test';
import {createCredentialStore, CREDENTIALS_KEY, LEFT_KEY, TTL_MS, ACTIVE_MS} from '../src/core/credentials.js';

const memory = () => {
    const items = new Map();
    return {
        items,
        getItem: key => items.get(key) ?? null,
        setItem: (key, value) => items.set(key, String(value)),
        removeItem: key => items.delete(key),
    };
};
const seat = {roomCode: 'ABCD', playerId: 'p1', playerToken: 't1'};

const setup = () => {
    const clock = {t: 1_000_000};
    const local = memory();
    const session = memory();
    let ids = 0;
    const store = createCredentialStore({local, session, now: () => clock.t, newId: () => `tab${++ids}`});
    return {clock, local, session, store};
};

test('a saved seat loads back, and expires after the time to live with no use', () => {
    const {clock, store} = setup();
    store.save(seat);
    assert.equal(store.load().playerToken, 't1');
    clock.t += TTL_MS - 1;
    assert.ok(store.load());
    clock.t += 1;
    assert.equal(store.load(), null);
});

test('using the seat keeps it alive past the first time to live', () => {
    const {clock, store} = setup();
    store.save(seat);
    for (let i = 0; i < 30; i++) {
        clock.t += TTL_MS / 4;
        store.touch(seat);
    }
    assert.ok(store.load());
});

test('the old per-tab entry is moved over once', () => {
    const {local, session, store} = setup();
    session.setItem(CREDENTIALS_KEY, JSON.stringify(seat));
    assert.equal(store.load().playerId, 'p1');
    assert.equal(session.getItem(CREDENTIALS_KEY), null);
    assert.ok(local.getItem(CREDENTIALS_KEY));
});

test('bad JSON, a missing field and a throwing storage read as nothing', () => {
    const {local, store} = setup();
    local.setItem(CREDENTIALS_KEY, '{nope');
    assert.equal(store.load(), null);
    local.setItem(CREDENTIALS_KEY, JSON.stringify({roomCode: 'ABCD'}));
    assert.equal(store.load(), null);

    const broken = {getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); }, removeItem() { throw new Error('denied'); }};
    const none = createCredentialStore({local: broken, session: broken});
    assert.doesNotThrow(() => none.save(seat));
    assert.equal(none.load(), null);
    assert.doesNotThrow(() => none.clear(seat));
});

test('clearing an older seat leaves a newer one alone', () => {
    const {store} = setup();
    store.save(seat);
    const newer = {roomCode: 'WXYZ', playerId: 'p2', playerToken: 't2'};
    store.save(newer);
    assert.equal(store.clear(seat), false);
    assert.equal(store.load().roomCode, 'WXYZ');
    assert.equal(store.clear(newer), true);
    assert.equal(store.load(), null);
});

test('a seat another tab is playing is not taken over until that tab goes quiet', () => {
    const clock = {t: 5_000_000};
    const local = memory();
    const tabA = createCredentialStore({local, session: memory(), now: () => clock.t, newId: () => 'A'});
    const tabB = createCredentialStore({local, session: memory(), now: () => clock.t, newId: () => 'B'});
    tabA.save(seat);
    assert.equal(tabA.ownedElsewhere(tabA.load()), false);
    assert.equal(tabB.ownedElsewhere(tabB.load()), true);
    clock.t += ACTIVE_MS;
    assert.equal(tabB.ownedElsewhere(tabB.load()), false);
});

test('a closed tab lets go, so the site opened again in a new tab gets straight back in', () => {
    const clock = {t: 5_000_000};
    const local = memory();
    const tabA = createCredentialStore({local, session: memory(), now: () => clock.t, newId: () => 'A'});
    const tabB = createCredentialStore({local, session: memory(), now: () => clock.t, newId: () => 'B'});
    tabA.save(seat);
    tabB.letGo(seat);
    assert.equal(tabB.ownedElsewhere(tabB.load()), true, 'another tab cannot let go for the owner');
    tabA.letGo(seat);
    assert.equal(tabB.ownedElsewhere(tabB.load()), false);
    assert.ok(tabB.load(), 'the seat is still kept for rejoining');
});

test('a refreshed tab keeps its tab id, so it is not shut out of its own seat', () => {
    const {local, session, clock} = setup();
    const first = createCredentialStore({local, session, now: () => clock.t, newId: () => 'one'});
    first.save(seat);
    const refreshed = createCredentialStore({local, session, now: () => clock.t, newId: () => 'two'});
    assert.equal(refreshed.ownedElsewhere(refreshed.load()), false);
});

test('a seat quit during a game is kept apart: never reopened by itself, found by its room code as typed', () => {
    const {local, store} = setup();
    const game = {roomCode: 'ABCD-EFGH', playerId: 'p1', playerToken: 't1'};
    store.save(game);
    store.clear(game);
    store.keepLeft(game);
    assert.equal(store.load(), null);
    assert.ok(local.items.has(LEFT_KEY));
    assert.equal(store.left('abcdefgh').playerToken, 't1');
    assert.equal(store.left(' ABCD-EFGH ').playerId, 'p1');
    assert.equal(store.left('WXYZ-1234'), null);
    assert.equal(store.left().roomCode, 'ABCD-EFGH');
});

test('a seat quit during a game expires, and saving any seat (joining again) replaces it', () => {
    const {clock, store} = setup();
    store.keepLeft(seat);
    clock.t += TTL_MS;
    assert.equal(store.left('ABCD'), null);

    store.keepLeft(seat);
    store.save({roomCode: 'WXYZ', playerId: 'p2', playerToken: 't2'});
    assert.equal(store.left(), null);
    assert.equal(store.load().playerId, 'p2');
});

test('a seat quit in a room that is gone is forgotten, but only for that room', () => {
    const {store} = setup();
    store.keepLeft({roomCode: 'ABCD-EFGH', playerId: 'p1', playerToken: 't1'});
    store.forgetLeft('WXYZ-1234');
    assert.ok(store.left('ABCD-EFGH'));
    store.forgetLeft('abcdefgh');
    assert.equal(store.left(), null);
});
