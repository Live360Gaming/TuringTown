import assert from 'node:assert/strict';
import {test} from 'node:test';
import {fitsIn, GagPicker, LobbyBanter, sayWhenQuiet} from '../src/core/narration/banter.js';
import {readFileSync, readdirSync, existsSync} from 'node:fs';

/** A banter on a fake clock. `advance(ms)` runs the timers due by then. */
function setup() {
    const said = [];
    let now = 0;
    const timers = new Map();
    let nextId = 1;
    const banter = new LobbyBanter({
        say: key => said.push(key),
        pools: {join: ['j1', 'j2'], wait: ['w1', 'w2', 'w3'], ready: ['r1']},
        setTimeout: (callback, ms) => {
            timers.set(nextId, {callback, at: now + ms});
            return nextId++;
        },
        clearTimeout: id => timers.delete(id),
        now: () => now,
        random: () => 0,
        timing: {firstWaitMs: 1000, waitMs: [5000, 6000], joinGapMs: 3000},
    });
    const advance = ms => {
        const until = now + ms;
        for (;;) {
            const due = [...timers.entries()].filter(([, t]) => t.at <= until).sort((a, b) => a[1].at - b[1].at)[0];
            if (!due) break;
            timers.delete(due[0]);
            now = due[1].at;
            due[1].callback();
        }
        now = until;
    };
    return {banter, said, advance, timers};
}

test('the picker deals every line once before any comes again, and never repeats the last one across decks', () => {
    let seed = 7;
    const picker = new GagPicker(() => ((seed = (seed * 9301 + 49297) % 233280) / 233280));
    const pool = ['a', 'b', 'c'];
    for (let round = 0; round < 20; round++) {
        const deal = [picker.pick(pool), picker.pick(pool), picker.pick(pool)];
        assert.deepEqual([...deal].sort(), pool);
        assert.notEqual(picker.pick(pool), deal[2]);
        picker.decks.clear();
        picker.last = deal[2];
    }
    assert.equal(picker.pick([]), null);
});

test('the picker keeps to the lines that fit, and does not use up the ones that do not', () => {
    const picker = new GagPicker(() => 0);
    const pool = ['long', 'short'];
    for (let i = 0; i < 3; i++) assert.equal(picker.pick(pool, key => key === 'short'), 'short');
    assert.equal(picker.pick(pool, () => false), null);
    assert.equal(picker.pick(pool), 'long');
});

test('a line fits when it ends before the stage does, and always in a stage with no set end', () => {
    assert.equal(fitsIn(4000, 5000), true);
    assert.equal(fitsIn(4000, 4100), false);
    assert.equal(fitsIn(4000, null), true);
});

test('a gag waits for the line being said, gives up when that takes too long, and says nothing on a screen that is gone', () => {
    const run = ({busyFor, liveFor = Infinity, key = 'gag'}) => {
        let now = 0;
        const said = [];
        const waiting = [];
        sayWhenQuiet({
            busy: () => now < busyFor,
            live: () => now < liveFor,
            pick: () => key,
            say: k => said.push(`${k}@${now}`),
            skip: () => said.push('skipped'),
            later: (callback, ms) => waiting.push([callback, ms]),
        }, {maxMs: 1000, everyMs: 200});
        while (waiting.length) {
            const [callback, ms] = waiting.shift();
            now += ms;
            callback();
        }
        return said;
    };
    assert.deepEqual(run({busyFor: 0}), ['gag@0']);
    assert.deepEqual(run({busyFor: 500}), ['gag@600']);
    assert.deepEqual(run({busyFor: 5000}), ['skipped']);
    assert.deepEqual(run({busyFor: 500, liveFor: 300}), []);
    assert.deepEqual(run({busyFor: 0, key: null}), ['skipped']);
});

test('the lobby waits, then gags every so often; a join or ready line resets the wait', () => {
    const {banter, said, advance} = setup();
    banter.start();
    advance(999);
    assert.deepEqual(said, []);
    advance(1);
    assert.equal(said.length, 1);
    assert.match(said[0], /^w/);
    advance(5000);
    assert.equal(said.length, 2);

    banter.joined();
    assert.match(said[2], /^j/);
    advance(4999);
    assert.equal(said.length, 3);
    banter.allReady();
    assert.equal(said[3], 'r1');
});

test('joins close together get one gag, and nothing is said once stopped', () => {
    const {banter, said, advance, timers} = setup();
    banter.start();
    banter.joined();
    advance(1000);
    banter.joined();
    assert.equal(said.filter(k => k.startsWith('j')).length, 1);
    advance(2000);
    banter.joined();
    assert.equal(said.filter(k => k.startsWith('j')).length, 2);

    banter.stop();
    banter.joined();
    banter.allReady();
    advance(60000);
    assert.equal(said.length, 2);
    assert.equal(timers.size, 0);
});

// The cast as registry.js names it (it cannot be imported here: it uses a JSON import and import.meta.glob).
const CAST = ['announcer', 'mayor', 'neighbor', 'computer'];
const registry = readFileSync(new URL('../src/narration/registry.js', import.meta.url), 'utf8');

function allLines() {
    const lists = [new URL('../src/narration/manifest.json', import.meta.url)];
    const games = new URL('../src/minigames/', import.meta.url);
    for (const game of readdirSync(games)) {
        const path = new URL(`${game}/data/narration.json`, games);
        if (existsSync(path)) lists.push(path);
    }
    return lists.flatMap(path => JSON.parse(readFileSync(path, 'utf8')));
}

test('every gag has a cast speaker, and each pool the TV draws from has lines', () => {
    for (const speaker of CAST) assert.match(registry, new RegExp(`\\b${speaker}: '`));
    const lines = allLines();
    const pool = (category, folder) => lines.filter(l => l.category === category && (!folder || l.file.startsWith(`${folder}/`)));
    for (const category of ['lobby_join', 'lobby_wait', 'lobby_ready', 'night_start']) assert.ok(pool(category).length >= 3, category);
    for (const game of ['witty-bits', 'shout-out', 'close-call']) assert.ok(pool('game_end', game).length >= 2, game);
    for (const line of lines.filter(l => l.speaker || l.category.startsWith('lobby') || l.category === 'night_start' || l.category === 'game_end'))
        assert.ok(CAST.includes(line.speaker), line.key);
});
