import assert from 'node:assert/strict';
import {test} from 'node:test';
import {cardSlots} from '../src/core/ui/AnswerCards.js';
import {REVEAL_MS} from '../src/core/ui/motionMath.js';
import {newerYours} from '../src/core/sessionState.js';
import {createPicks} from '../src/minigames/turing-town/picks.js';
import {
    caughtByTie, draftToSend, LINE_AT_MS, lineupInstruction, mostRobotic, ordinal, PICKS_AT_MS, revealElapsed, revealLines, revealSummary,
    saidThisRound, tooManyForAVote, TRUTH_AT_MS, worthNow, writingNote,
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
    const yours = {choices: ['2'], answers: ['1'], tookMs: 12380, points: 440, total: 1250, place: 1};
    assert.deepEqual(revealLines(REVEAL, yours, false), {title: 'Look at the TV'});
    assert.deepEqual(revealLines(REVEAL, null, true), {title: 'Look at the TV'});
    assert.deepEqual(revealLines(REVEAL, yours, true), {
        title: 'You caught the AI!',
        body: '2 people thought your answer was the AI\'s.',
        detail: 'Locked in after 12.4 s.\n+440 points. You have 1250, 1st place.\nOne round left, worth 750 a pick.',
    });
});

test('the phone copes with no card, no pick and no time, and the last round promises no other', () => {
    assert.deepEqual(revealLines({...REVEAL, round: 4}, {choices: ['1'], answers: [null], tookMs: null, points: 0, total: null, place: null}, true),
        {title: 'You got fooled!', body: 'A human wrote 1 of your picks.', detail: 'Not locked in, so it paid the least.\n+0 points.'});
    assert.deepEqual(revealLines({...REVEAL, nextValue: null}, {choices: [], answers: ['2'], points: 0, total: 0, place: 3}, true),
        {title: 'No pick', body: '1 person thought your answer was the AI\'s.', detail: '+0 points. You have 0, 3rd place.'});
});

test('with two AIs the phone says how many were caught', () => {
    const data = {round: 1, rounds: 4, cards: [{id: '1', picks: 0, wasAi: true}, {id: '2', picks: 1, wasAi: true}, {id: '3', picks: 1, wasAi: false}]};
    const title = choices => revealLines(data, {choices, answers: [null]}, true).title;
    assert.equal(title(['1', '2']), 'You caught them both!');
    assert.equal(title(['2', '3']), 'You caught one of two!');
    assert.equal(title(['3']), 'You got fooled!');
});

test('the TV tells the quickest catch without a name, and nothing when nobody locked one in', () => {
    assert.equal(revealSummary({spotted: 2, players: 3, fastestMs: 8049}), '2 of 3 caught an AI. Fastest: 8.0 s.');
    assert.equal(revealSummary({spotted: 0, players: 3, fastestMs: null}), '0 of 3 caught an AI.');
});

test('a pick pays in full at first, then less every second down to the least', () => {
    // The same numbers as CardScoringTests on the server.
    const data = {value: 250, scoring: {durationMs: 70000, fullMs: 5000, least: 50, wrongCost: 125}};
    assert.deepEqual([70000, 65000, 32500, 0].map(left => worthNow(data, left)), [250, 250, 150, 50]);
    assert.equal(worthNow(data, null), 250);
    assert.equal(worthNow({value: 250}, 1000), 250);
});

test('only in the last round are too many picks no vote', () => {
    const cards = ['1', '2', '3', '4'].map(id => ({id}));
    const last = {round: 4, rounds: 4, cards};
    assert.deepEqual([1, 2, 3].map(count => tooManyForAVote(last, '1', count)), [false, false, true]);
    assert.equal(tooManyForAVote({...last, round: 3}, '1', 3), false);
    // Three cards, one your own: two is all of them.
    assert.equal(tooManyForAVote({...last, cards: cards.slice(0, 3)}, '1', 2), true);
    assert.equal(tooManyForAVote({...last, cards: cards.slice(0, 2)}, '1', 1), false);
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
    assert.match(lineupInstruction({round: 3, rounds: 4}), /^One or two/);
    assert.match(lineupInstruction({round: 4, rounds: 4}), /humans win/);
});

test('the most robotic human is whoever\'s own answers drew the most picks over the game', () => {
    const card = (alias, picks, wasAi = false) => ({playerId: alias, alias, picks, wasAi});
    assert.equal(mostRobotic([{cards: [card('Ann', 1), card('Bot', 5, true)]}, {cards: [card('Ann', 1), card('Bob', 1)]}]), 'Most robotic human: Ann, 2 picks.');
    assert.equal(mostRobotic([{cards: [card('Ann', 1), card('Bob', 1), card('Cy', 1)]}]), 'Most robotic humans: Ann, Bob and Cy, 1 pick each.');
    assert.equal(mostRobotic([{cards: [card('Ann', 0), card('Bot', 2, true)]}]), '');
    assert.equal(mostRobotic(), '');
});

test('marks can be changed until they are locked in, and a refusal goes back to what the server took', () => {
    const picks = createPicks();
    const mark = id => {
        picks.toggle(id);
        return [picks.send(), picks.selected];
    };
    const first = mark('1'), second = mark('2');
    assert.deepEqual(picks.selected, ['1', '2']);
    // The replies come out of order: the newest one the server took counts.
    picks.take(...second);
    picks.take(...first);
    mark('1');
    assert.deepEqual(picks.selected, ['2']);
    picks.undo();
    assert.deepEqual(picks.selected, ['1', '2']);

    picks.lock();
    picks.toggle('3');
    assert.deepEqual([picks.selected, picks.locked], [['1', '2'], true]);
});

test('a refreshed phone gets its marks back, and the opening "nothing marked" never clears a quick first tap', () => {
    const picks = createPicks();
    picks.restore(null);
    picks.restore({choices: [], submitted: false});
    picks.toggle('3');
    picks.send();
    picks.restore({choices: [], submitted: false});
    assert.deepEqual([picks.selected, picks.locked], [['3'], false]);
    picks.restore({choices: ['1', '2'], submitted: true});
    assert.deepEqual([picks.selected, picks.locked], [['1', '2'], true]);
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
