import { test } from 'node:test';
import assert from 'node:assert/strict';
import { lineHash, lineStatus, sentences, settingsFor, spokenText } from '../src/plan.js';
import { setDuration } from '../src/manifest-edit.js';
import { readLines } from '../src/lists.js';

const settings = { model: 'm', dtype: 'fp32', voice: 'v', speed: 1, audio: {}, pronounce: { Turing: 'Tyooring' } };

test('pronunciations apply to whole words only and leave the transcript alone', () => {
    assert.equal(spokenText('Welcome to Turing Town.', settings.pronounce), 'Welcome to Tyooring Town.');
    assert.equal(spokenText('Turingly', settings.pronounce), 'Turingly');
    assert.equal(spokenText('no change', {}), 'no change');
    assert.throws(() => spokenText('x', { x: '/eks/' }), /plain respelling/);
});

test('a line is regenerated when its transcript, the voice or a pronunciation it uses changes', () => {
    const entry = { key: 'welcome', transcript: 'Welcome to Turing Town.' };
    const generated = { welcome: { transcript: entry.transcript, hash: lineHash(entry.transcript, settings) } };
    assert.equal(lineStatus(entry, generated, settings), 'current');
    assert.equal(lineStatus({ ...entry, key: 'other' }, generated, settings), 'new');
    assert.equal(lineStatus({ ...entry, transcript: 'Hi.' }, generated, settings), 'transcript');
    assert.equal(lineStatus(entry, generated, { ...settings, voice: 'w' }), 'settings');
    assert.equal(lineStatus(entry, generated, { ...settings, pronounce: {} }), 'settings');
    assert.equal(lineStatus(entry, generated, { ...settings, pronounce: { ...settings.pronounce, Bot: 'x' } }), 'current');
});

test('a list\'s block overrides the shared settings; pronounce and audio merge key by key', () => {
    const config = { voice: 'a', speed: 1, pronounce: { X: 'x' }, audio: { lufs: -16, tail: 200 },
        lists: { game: { voice: 'b', pronounce: { Y: 'y' }, audio: { tail: 300 } } } };
    assert.deepEqual(settingsFor(config, 'game'),
        { voice: 'b', speed: 1, pronounce: { X: 'x', Y: 'y' }, audio: { lufs: -16, tail: 300 }, pauses: {} });
    assert.deepEqual(settingsFor(config, 'night'), { voice: 'a', speed: 1, pronounce: { X: 'x' }, audio: { lufs: -16, tail: 200 }, pauses: {} });
});

test('a line is cut into sentences, with a longer pause after a question or an exclamation and none at the end', () => {
    const pauses = { sentenceMs: 400, emphaticMs: 550 };
    assert.deepEqual(sentences('Welcome to Turing Town. Who is real? Find out!', pauses), [
        { text: 'Welcome to Turing Town.', pauseMs: 400 },
        { text: 'Who is real?', pauseMs: 550 },
        { text: 'Find out!', pauseMs: 0 },
    ]);
    assert.deepEqual(sentences('Wait... then go.', pauses).map(s => s.pauseMs), [400, 0]);
    assert.deepEqual(sentences('Version 1.1 ships today.', pauses), [{ text: 'Version 1.1 ships today.', pauseMs: 0 }]);
    assert.deepEqual(sentences('One. Two.').map(s => s.pauseMs), [0, 0]);
});

test('setDuration changes only the number on that key\'s line and keeps CRLF', () => {
    const text = '[\r\n  {"key": "a", "durationMs": 100},\r\n  {"key": "ab", "durationMs": 200}\r\n]\r\n';
    assert.equal(setDuration(text, 'a', 1234.4), '[\r\n  {"key": "a", "durationMs": 1234},\r\n  {"key": "ab", "durationMs": 200}\r\n]\r\n');
    assert.throws(() => setDuration(text, 'missing', 1));
});

test('the lists are found and every key is unique', () => {
    const keys = readLines().map(l => l.entry.key);
    assert.ok(keys.includes('goodbye_thanks') && keys.includes('welcome'));
    assert.equal(new Set(keys).size, keys.length);
});

test('a line with a speaker takes that character\'s voice from the cast, over its list', () => {
    const config = { voice: 'a', speed: 1, pauses: { sentenceMs: 400 },
        lists: { night: { speed: 1.1 } }, cast: { mayor: { voice: 'george', speed: 0.95, pauses: { emphaticMs: 600 } } } };
    const s = settingsFor(config, 'night', 'mayor');
    assert.equal(s.voice, 'george');
    assert.equal(s.speed, 0.95);
    assert.deepEqual(s.pauses, { sentenceMs: 400, emphaticMs: 600 });
    assert.equal(s.cast, undefined);
    assert.equal(settingsFor(config, 'night').voice, 'a');
    assert.throws(() => settingsFor(config, 'night', 'ghost'), /Unknown speaker/);
});
