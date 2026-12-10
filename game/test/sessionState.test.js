import assert from 'node:assert/strict';
import {test} from 'node:test';
import {acceptsProgress, acceptsState, isLobbyRoster, mergeYou, presenceChanges, robotFor} from '../src/core/sessionState.js';

test('a state only ever moves forward', () => {
    assert.equal(acceptsState(null, {seq: 1}), true);
    assert.equal(acceptsState({seq: 5}, {seq: 6}), true);
    assert.equal(acceptsState({seq: 5}, {seq: 5}), false);
    assert.equal(acceptsState({seq: 5}, {seq: 4}), false);
});

test('a progress count for a stage already past is dropped', () => {
    assert.equal(acceptsProgress(null, {stageSeq: 1}), true);
    assert.equal(acceptsProgress({stageSeq: 3}, {stageSeq: 3}), true);
    // A count can arrive before its state does.
    assert.equal(acceptsProgress({stageSeq: 3}, {stageSeq: 4}), true);
    assert.equal(acceptsProgress({stageSeq: 3}, {stageSeq: 2}), false);
    assert.equal(acceptsProgress({stageSeq: 3}, null), false);
});

test('a lobby roster is anonymous seats; a game roster has aliases', () => {
    assert.equal(isLobbyRoster([{id: 'a'}, {id: 'b'}]), true);
    assert.equal(isLobbyRoster([{id: 'a', alias: 'Red Apple'}]), false);
    assert.equal(isLobbyRoster([]), false);
});

test('in a game the own entry replaces you, keeping the leader flag the game roster never sets', () => {
    const you = {id: 'me', alias: 'Red Apple', leader: true, alive: true};
    const merged = mergeYou(you, 'seat-1', [{id: 'me', alias: 'Red Apple', leader: false, alive: false}]);
    assert.deepEqual(merged, {id: 'me', alias: 'Red Apple', leader: true, alive: false});
});

test('in the lobby only the own seat\'s flags are taken, found by the lobby key', () => {
    const you = {id: 'me', alias: 'Red Apple', ready: false, leader: false};
    const merged = mergeYou(you, 'seat-1', [{id: 'seat-1', ready: true, leader: true, connected: true, alive: true}, {id: 'seat-2', ready: false}]);
    assert.deepEqual(merged, {id: 'me', alias: 'Red Apple', ready: true, leader: true, connected: true, alive: true});
    // Not found: unchanged. Not joined yet: nothing to merge.
    assert.equal(mergeYou(you, 'gone', [{id: 'seat-2'}]), you);
    assert.equal(mergeYou(null, 'seat-1', []), null);
});

test('presence reports who dropped, came back and was cleared', () => {
    const before = [{id: 'a', alias: 'A', connected: true}, {id: 'b', alias: 'B', connected: false}, {id: 'c', alias: 'C', connected: true}];
    const after = [{id: 'a', alias: 'A', connected: false}, {id: 'b', alias: 'B', connected: true}];
    assert.deepEqual(presenceChanges(before, after).map(c => `${c.player.id}:${c.status}`), ['a:disconnected', 'b:reconnected', 'c:removed']);
});

test('going between the lobby and a game is not presence: the ids differ by design', () => {
    const lobby = [{id: 'seat-1', connected: true}];
    const game = [{id: 'player-1', alias: 'A', connected: true}];
    assert.deepEqual(presenceChanges(lobby, game), []);
    assert.deepEqual(presenceChanges(game, lobby), []);
});

test('a player found out is always drawn as the same robot', () => {
    const keys = ['robot_01', 'robot_02', 'robot_03'];
    const id = '6f1c2a90-0000-4000-8000-000000000001';
    assert.equal(robotFor(id, keys), robotFor(id, keys));
    assert.ok(keys.includes(robotFor(id, keys)));
    const spread = new Set(Array.from({length: 30}, (_, i) => robotFor(`player-${i}`, keys)));
    assert.equal(spread.size, keys.length);
});
