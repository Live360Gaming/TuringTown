import assert from 'node:assert/strict';
import {test} from 'node:test';
import {NAME_KEY, NAME_MAX, saveName, savedName, whoWasWho} from '../src/core/playerName.js';

const memory = () => {
    const map = new Map();
    return {map, getItem: k => map.get(k) ?? null, setItem: (k, v) => map.set(k, v), removeItem: k => map.delete(k)};
};

test('the name is remembered for the next join, and an empty one forgets it', () => {
    const storage = memory();
    assert.equal(savedName(storage), '');
    saveName('Sam', storage);
    assert.equal(savedName(storage), 'Sam');
    saveName('', storage);
    assert.equal(storage.map.has(NAME_KEY), false);
    storage.setItem(NAME_KEY, 'x'.repeat(50));
    assert.equal(savedName(storage).length, NAME_MAX);
});

test('storage that is missing or throws only means the name is not remembered', () => {
    const broken = {getItem() { throw new Error('no'); }, setItem() { throw new Error('no'); }, removeItem() { throw new Error('no'); }};
    for (const storage of [null, broken]) {
        saveName('Sam', storage);
        assert.equal(savedName(storage), '');
    }
});

test('the Finale pairs aliases with the names given, and leaves out whoever gave none', () => {
    const roles = [{playerId: 'a', alias: 'Red Apple'}, {playerId: 'b', alias: 'Blue Kiwi', wasBot: true}, {playerId: 'c', alias: 'Purple Mango'}];
    assert.deepEqual(whoWasWho(roles, [{playerId: 'c', name: 'Sam'}]), ['Purple Mango was Sam']);
    assert.deepEqual(whoWasWho(roles), []);
});
