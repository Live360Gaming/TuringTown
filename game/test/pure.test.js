import assert from 'node:assert/strict';
import {afterEach, test} from 'node:test';
import {formatNumber, parseGuess, withUnit} from '../src/minigames/close-call/format.js';
import {chatHint, hotSeatCard, meterLine, roundTitle} from '../src/minigames/turing-town/rounds.js';
import {visibleArea} from '../src/core/viewport.js';
import {hubErrorMessage} from '../src/core/gameHub.js';

// Small pure helpers the screens lean on: Close Call's number reading, Turing Town's round words, the visible band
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

test('each round has its title, hint and hot seat card', () => {
    assert.equal(roundTitle({data: {kind: 'RapidFire'}}), 'Five Questions');
    assert.equal(roundTitle({data: {kind: 'Final'}}), 'The Final');
    assert.equal(roundTitle({}), 'Discuss');

    const hotSeat = {kind: 'HotSeat', hotSeat: {alias: 'Red Apple'}, topic: 'Pizza?', shownAnswer: 'pineapple'};
    assert.equal(chatHint(hotSeat), 'Red Apple is on the hot seat. Question them!');
    assert.equal(chatHint({kind: 'Final'}), 'Last chance to talk. The next vote decides it.');
    assert.equal(chatHint({kind: 'RapidFire'}), '');
    assert.equal(hotSeatCard(hotSeat), 'Pizza?\n"pineapple" (probably not theirs)');
    assert.equal(hotSeatCard({...hotSeat, shownAnswer: null}), 'Pizza?\n"said nothing" (probably not theirs)');
    assert.equal(hotSeatCard({kind: 'Final'}), '');
});

test('the meter line names at most four suspects with votes', () => {
    assert.equal(meterLine(), '');
    assert.equal(meterLine([{alias: 'A', percent: 0, votes: 0}]), '');
    const meter = ['A', 'B', 'C', 'D', 'E'].map((alias, i) => ({alias, percent: 50 - i * 10, votes: 1}));
    assert.equal(meterLine(meter), 'Suspicion: A 50%   B 40%   C 30%   D 20%');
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
