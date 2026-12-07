import assert from 'node:assert/strict';
import {test} from 'node:test';
import {lineupLine, pickedTitles} from '../src/core/lineup.js';

const availableGames = [
    {id: 'turing-town', title: 'Turing Town'},
    {id: 'shout-out', title: 'Shout Out'},
];
const room = (games, finalReveal = true) => ({availableGames, settings: {games, finalReveal}});

test('no games picked means the AI picks', () => {
    assert.deepEqual(pickedTitles(room([])), []);
    assert.equal(lineupLine(room([])), "The AI picks tonight's games.");
    assert.equal(lineupLine(null), "The AI picks tonight's games.");
});

test("the host's order is named in order", () => {
    assert.deepEqual(pickedTitles(room(['shout-out', 'turing-town'])), ['Shout Out', 'Turing Town']);
    assert.equal(lineupLine(room(['shout-out', 'turing-town'])), 'Tonight: Shout Out → Turing Town.');
});

test('a single game says whether the final reveal follows', () => {
    assert.equal(lineupLine(room(['shout-out'])), 'One game: Shout Out, then the final reveal.');
    assert.equal(lineupLine(room(['shout-out'], false)), 'One game: Shout Out.');
});
