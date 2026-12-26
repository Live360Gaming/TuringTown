import assert from 'node:assert/strict';
import {afterEach, test} from 'node:test';
import {formatNumber, parseGuess, withUnit} from '../src/minigames/close-call/format.js';
import {pickHint, roundFor, roundTitle, writingTitle} from '../src/minigames/turing-town/rounds.js';
import {visibleArea} from '../src/core/viewport.js';
import {hubErrorMessage} from '../src/core/gameHub.js';

// Small pure helpers the screens lean on: Close Call's number reading, Turing Town's round words and points, the visible band
// above a phone keyboard, and the readable part of a hub error.

test('a guess is read however a player types the number', () => {
    assert.equal(parseGuess('8849'), 8849);
    assert.equal(parseGuess(' 8 849 '), 8849);
    assert.equal(parseGuess('8,849'), 8849);
    assert.equal(parseGuess('1,234,567'), 1234567);
    assert.equal(parseGuess('42.195'), 42.195);
    assert.equal(parseGuess('42,2'), 42.2);
    assert.equal(parseGuess('1,234.5'), 1234.5);
    assert.equal(parseGuess('-3'), -3);
    assert.equal(parseGuess('.5'), 0.5);
});

test('anything that is not one number is no guess', () => {
    for (const text of ['', '   ', null, undefined, 'abc', '12abc', '1.2.3', '--1', '1e5']) assert.equal(parseGuess(text), null, String(text));
});

test('numbers are written with separators, and a year without', () => {
    assert.equal(formatNumber(8849), '8,849');
    assert.equal(formatNumber(42.19512), '42.195');
    assert.equal(formatNumber(null), '');
    assert.equal(withUnit(8849, 'metres'), '8,849 metres');
    assert.equal(withUnit(1969.4, 'year'), '1969');
    assert.equal(withUnit(null, 'metres'), '');
});

test('a round\'s title says what it is worth once points have been explained', () => {
    assert.equal(roundTitle({round: 1, rounds: 4, value: 250}), 'Round 1 of 4');
    assert.equal(roundTitle({round: 3, rounds: 4, value: 500}), 'Round 3 of 4: 500 points');
    assert.equal(roundTitle({round: 3, rounds: 4}), 'Round 3 of 4');
});

test('the phone says how many cards are the AI\'s, when to bluff, and which round decides', () => {
    assert.equal(pickHint({round: 1, rounds: 4, aiCards: 1}), 'Tap the AI\'s answer.');
    assert.equal(pickHint({round: 1, rounds: 4, aiCards: 2}), 'The AI wrote 2 of these. Tap one.');
    assert.equal(pickHint({round: 2, rounds: 4, chat: true, aiCards: 1}), 'Tap the AI\'s answer. Then bluff in the chat.');
    assert.equal(pickHint({round: 3, rounds: 4, chat: true, aiCards: 1}), 'Tap the AI\'s answer.');
    assert.match(pickHint({round: 4, rounds: 4, chat: true, aiCards: 2}), /decides/);
});

test('the phone\'s title over the answer box follows the round', () => {
    assert.deepEqual([1, 2, 3, 4].map(round => writingTitle({round, rounds: 4})),
        ['Type a short answer', 'Write like an AI. Fool people.', 'Double points', 'This one decides it']);
    assert.equal(writingTitle({round: 3, rounds: 5}), 'Type a short answer');
});

test('a phone works out its own round from its pick and its own card', () => {
    const data = {value: 500, cards: [{id: '1', picks: 2, wasAi: false}, {id: '2', picks: 1, wasAi: true}, {id: '3', picks: 0, wasAi: false}]};
    const round = roundFor(data, {choice: '2', answers: ['1']});
    assert.equal(round.picked.id, '2');
    assert.equal(round.own.id, '1');
    assert.equal(round.points, 1500);
    assert.equal(roundFor(data, {choice: '1', answers: ['3']}).points, 0);
    // No pick and no card (a late phone), or nothing told yet.
    assert.deepEqual(roundFor(data, {choice: null, answers: [null]}), {picked: null, own: null, points: 0});
    assert.deepEqual(roundFor(data, null), {picked: null, own: null, points: 0});
});

afterEach(() => {
    delete globalThis.window;
});

test('without a visual viewport the whole page is visible', () => {
    globalThis.window = {innerHeight: 800};
    assert.deepEqual(visibleArea(), {top: 0, height: 800, keyboard: 0});
});

test('browser chrome settling is not a keyboard, but a keyboard is', () => {
    globalThis.window = {innerHeight: 800, visualViewport: {height: 760, offsetTop: 0}};
    assert.deepEqual(visibleArea(), {top: 0, height: 800, keyboard: 0});

    globalThis.window = {innerHeight: 800, visualViewport: {height: 450, offsetTop: 0}};
    assert.deepEqual(visibleArea(), {top: 0, height: 450, keyboard: 350});

    // iOS pans the visual viewport to the focused box.
    globalThis.window = {innerHeight: 800, visualViewport: {height: 450, offsetTop: 120}};
    assert.deepEqual(visibleArea(), {top: 120, height: 450, keyboard: 230});
});

test('a hub error is cut down to the server\'s own words', () => {
    const wrapped = new Error("An unexpected error occurred invoking 'Act' on the server. HubException: Slow down a little.");
    assert.equal(hubErrorMessage(wrapped), 'Slow down a little.');
    assert.equal(hubErrorMessage(new Error('Connection lost.')), 'Connection lost.');
    assert.equal(hubErrorMessage('plain text'), 'plain text');
});
