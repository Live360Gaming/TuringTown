import assert from 'node:assert/strict';
import {test} from 'node:test';
import {readFileSync} from 'node:fs';
import {createCueBook} from '../src/core/cues.js';
import {CUES as NIGHT} from '../src/minigames/game-night/data/cues.js';
import {CUES as SHOUT} from '../src/minigames/shout-out/data/cues.js';
import {CUES as TOWN, lineupCue, writingCue as townWritingCue} from '../src/minigames/turing-town/data/cues.js';
import {CUES as WITTY, writingCue} from '../src/minigames/witty-bits/data/cues.js';

const lines = ['narration/manifest.json', 'minigames/witty-bits/data/narration.json', 'minigames/shout-out/data/narration.json',
    'minigames/turing-town/data/narration.json']
    .flatMap(file => JSON.parse(readFileSync(new URL(`../src/${file}`, import.meta.url), 'utf8')));
const cues = [NIGHT, WITTY, SHOUT, TOWN].flatMap(game => Object.values(game));

test('a cue is short, and the voice says exactly the words on screen', () => {
    for (const cue of cues) {
        assert.ok(cue.tv.split(/\s+/).length <= 12, cue.tv);
        const line = lines.find(l => l.key === cue.voice);
        assert.equal(line?.transcript, cue.tv);
        assert.equal(line.category, 'cue');
        assert.ok(line.durationMs <= 4000, `${cue.voice} lasts ${line.durationMs} ms`);
    }
});

test('every recorded cue is used', () => {
    assert.deepEqual(lines.filter(l => l.category === 'cue').map(l => l.key).sort(), cues.map(c => c.voice).sort());
});

test('each writing stage of Witty Bits teaches only what is new', () => {
    assert.equal(writingCue({round: 1}), WITTY.write);
    assert.equal(writingCue({round: 2}), WITTY.double);
    assert.equal(writingCue({round: 3}), null);
    assert.equal(writingCue({round: 3, lastBit: true}), WITTY.lastBit);
});

test('Turing Town teaches one thing at a time, and never says how many AIs a round has', () => {
    assert.deepEqual([1, 2, 3, 4].map(round => townWritingCue({round, rounds: 4})), [TOWN.write, null, TOWN.double, TOWN.last]);
    // The round before the last doubles, whatever the number of rounds.
    assert.equal(townWritingCue({round: 4, rounds: 5}), TOWN.double);
    assert.equal(townWritingCue({round: 3, rounds: 5}), null);
    assert.deepEqual([1, 2, 3, 4].map(round => lineupCue({round})), [TOWN.tap, TOWN.speed, null, null]);
    assert.match(TOWN.tap.tv, /^One or two/);
});

test('a cue heard once stays heard until the night is over, also after a refresh', () => {
    const data = new Map();
    const storage = {getItem: k => data.get(k) ?? null, setItem: (k, v) => data.set(k, v), removeItem: k => data.delete(k)};
    const book = createCueBook(storage);
    assert.equal(book.heard('a'), false);
    book.markHeard('a');
    assert.equal(book.heard('a'), true);
    assert.equal(createCueBook(storage).heard('a'), true);
    assert.equal(createCueBook(storage).heard('b'), false);
    book.forget();
    assert.equal(book.heard('a'), false);
    assert.equal(createCueBook(storage).heard('a'), false);
});

test('missing, refusing or damaged storage only means a cue is said again', () => {
    const refusing = {getItem: () => { throw new Error('no'); }, setItem: () => { throw new Error('no'); }, removeItem: () => { throw new Error('no'); }};
    for (const storage of [null, refusing, {getItem: () => '{oops', setItem: () => {}}, {getItem: () => '{}', setItem: () => {}}]) {
        const book = createCueBook(storage);
        assert.equal(book.heard('a'), false);
        book.markHeard('a');
        assert.equal(book.heard('a'), true);
        book.forget();
        assert.equal(book.heard('a'), false);
    }
});
