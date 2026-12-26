import assert from 'node:assert/strict';
import {test} from 'node:test';
import {cardSlots} from '../src/core/ui/AnswerCards.js';
import {REVEAL_MS} from '../src/core/ui/motionMath.js';
import {newerYours} from '../src/core/sessionState.js';
import {createPicks} from '../src/minigames/turing-town/picks.js';
import {
    bestLiar, caughtByTie, draftToSend, LINE_AT_MS, lineupInstruction, ordinal, PICKS_AT_MS, revealElapsed, revealLines, saidThisRound,
    TRUTH_AT_MS, writingNote,
} from '../src/minigames/turing-town/rounds.js';

test('what is typed is sent only in the last seconds, and only when it is new', () => {
    assert.equal(draftToSend(2000, ' a raccoon ', null), 'a raccoon');
    assert.equal(draftToSend(900, 'a raccoon', 'an otter'), 'a raccoon');
    assert.equal(draftToSend(2001, 'a raccoon', null), null);
    assert.equal(draftToSend(0, 'a raccoon', null), null);
    assert.equal(draftToSend(null, 'a raccoon', null), null);
    assert.equal(draftToSend(1000, '   ', null), null);
    assert.equal(draftToSend(1000, 'a raccoon', 'a raccoon'), null);
});

test('the chat shows only what was said this round', () => {
    const lines = [{round: 2, text: 'is 2 yours?'}, {round: 3, text: 'hm'}];
    assert.deepEqual(lines.filter(line => saidThisRound(line, {round: 3})).map(line => line.text), ['hm']);
});

test('the reveal goes picks, truth, meaning, and settles within its budget', () => {
    assert.ok(PICKS_AT_MS + 600 < TRUTH_AT_MS && TRUTH_AT_MS < LINE_AT_MS);
    // The longest animations: the burst (600 ms) at the truth, the line's fade (240 ms).
    assert.ok(TRUTH_AT_MS + 600 <= REVEAL_MS && LINE_AT_MS + 240 <= REVEAL_MS);
});

test('a screen that saw the Reveal begin counts from there; one that joins works it out from the time left', () => {
    assert.equal(revealElapsed(0, 5000), 0);
    assert.equal(revealElapsed(40, 11960), 40);
    assert.equal(revealElapsed(null, 11500), 500);
    assert.ok(revealElapsed(null, 6000) > LINE_AT_MS);
    assert.equal(revealElapsed(null, 12300), 0);
    assert.equal(revealElapsed(null, null), 0);
});

const REVEAL = {round: 3, rounds: 4, value: 500, nextValue: 750, cards: [{id: '1', picks: 2, wasAi: false}, {id: '2', picks: 1, wasAi: true}]};

test('the phone says nothing before the cards turn, or before it knows its own part', () => {
    const yours = {choice: '2', answers: ['1'], total: 2250, place: 1};
    assert.deepEqual(revealLines(REVEAL, yours, false), {title: 'Look at the TV'});
    assert.deepEqual(revealLines(REVEAL, null, true), {title: 'Look at the TV'});
    assert.deepEqual(revealLines(REVEAL, yours, true), {
        title: 'You caught the AI!',
        body: '2 people thought your answer was the AI\'s.',
        detail: '+1500 points. You have 2250, 1st place.\nOne round left, worth 750 a pick.',
    });
});

test('the phone copes with no card, no pick and no score, and the last round promises no other', () => {
    assert.deepEqual(revealLines({...REVEAL, round: 4}, {choice: '1', answers: [null], total: null, place: null}, true),
        {title: 'You got fooled!', body: 'A human wrote that one.', detail: '+0 points.'});
    assert.deepEqual(revealLines({...REVEAL, nextValue: null}, {choice: null, answers: ['2'], total: 0, place: 3}, true),
        {title: 'No pick', body: '1 person thought your answer was the AI\'s.', detail: '+500 points. You have 0, 3rd place.'});
});

test('places read as people say them', () => {
    assert.deepEqual([1, 2, 3, 4, 11, 12, 13, 21].map(ordinal), ['1st', '2nd', '3rd', '4th', '11th', '12th', '13th', '21st']);
});

test('a tie is explained only when an AI card was caught by one with a human', () => {
    const cards = (...list) => list.map(([picks, wasAi], i) => ({id: String(i + 1), picks, wasAi}));
    assert.equal(caughtByTie({accused: '2', cards: cards([1, false], [1, true])}), true);
    assert.equal(caughtByTie({accused: '2', cards: cards([1, false], [2, true])}), false);
    assert.equal(caughtByTie({accused: '1', cards: cards([1, true], [1, true], [0, false])}), false);
    assert.equal(caughtByTie({accused: '1', cards: cards([1, false], [1, false])}), false);
    assert.equal(caughtByTie({accused: null, cards: cards([0, false], [0, true])}), false);
});

test('the TV says why a round was skipped, but the last round\'s rule comes first', () => {
    assert.match(writingNote({round: 1, rounds: 4}), /^Nobody sees/);
    assert.match(writingNote({round: 2, rounds: 4, skipped: true}), /^Too few answers/);
    assert.match(writingNote({round: 4, rounds: 4, skipped: true}), /most-picked/);
    assert.match(lineupInstruction({round: 2, rounds: 4}), /phone hidden/);
    assert.match(lineupInstruction({round: 3, rounds: 4}), /^Tap the AI's answer/);
});

test('the best liar is whoever\'s own answers drew the most picks over the game', () => {
    const card = (alias, picks, wasAi = false) => ({playerId: alias, alias, picks, wasAi});
    assert.equal(bestLiar([{cards: [card('Ann', 1), card('Bot', 5, true)]}, {cards: [card('Ann', 1), card('Bob', 1)]}]), 'Best liar: Ann, 2 picks.');
    assert.equal(bestLiar([{cards: [card('Ann', 1), card('Bob', 1), card('Cy', 1)]}]), 'Best liars: Ann, Bob and Cy, 1 pick each.');
    assert.equal(bestLiar([{cards: [card('Ann', 0), card('Bot', 2, true)]}]), '');
    assert.equal(bestLiar(), '');
});

test('a second pick that is refused leaves the first, and an older reply never replaces a newer pick', () => {
    const picks = createPicks();
    const first = picks.send();
    picks.send(); // refused: never taken
    picks.take(first, '1');
    assert.equal(picks.picked, '1');

    const third = picks.send();
    const fourth = picks.send();
    picks.take(fourth, '4');
    picks.take(third, '3');
    assert.equal(picks.picked, '4');

    picks.restore(null);
    assert.equal(picks.picked, '4');
    picks.restore('2');
    assert.equal(picks.picked, '2');
});

test('a late join result does not undo a newer YourTurn', () => {
    const newer = {stageSeq: 8, answers: ['2']};
    assert.equal(newerYours(newer, {stageSeq: 7}, 7), newer);
    assert.equal(newerYours(newer, null, 7), newer);
    assert.deepEqual(newerYours({stageSeq: 7}, {stageSeq: 7, choice: '1'}, 7), {stageSeq: 7, choice: '1'});
    assert.equal(newerYours({stageSeq: 7}, null, 8), null);
    assert.equal(newerYours(null, undefined, 8), null);
});

test('up to ten answer cards fit the TV under the longest prompt, in both layouts', () => {
    // The bottom of a three-line prompt plus the gap, under the Lineup's header and the Reveal's.
    for (let count = 3; count <= 10; count++) {
        for (const [top, strip, opts] of [[315, 0, {gapY: 24, rowH: count <= 6 ? 190 : 150}], [277, 48, {}]]) {
            for (const {x, y, w, h} of cardSlots(count, top, opts)) {
                assert.ok(y + h / 2 + strip <= 720, `${count} cards end at ${y + h / 2 + strip}`);
                assert.ok(x - w / 2 >= 0 && x + w / 2 <= 1280, `${count} cards are too wide`);
            }
        }
    }
});
