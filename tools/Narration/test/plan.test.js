import { test } from 'node:test';
import assert from 'node:assert/strict';
import { lineHash, lineStatus, settingsFor, spokenText } from '../src/plan.js';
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
        { voice: 'b', speed: 1, pronounce: { X: 'x', Y: 'y' }, audio: { lufs: -16, tail: 300 } });
    assert.deepEqual(settingsFor(config, 'night'), { voice: 'a', speed: 1, pronounce: { X: 'x' }, audio: { lufs: -16, tail: 200 } });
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
