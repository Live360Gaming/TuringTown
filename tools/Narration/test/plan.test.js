import { test } from 'node:test';
import assert from 'node:assert/strict';
import { lineHash, lineSettings, lineStatus, sentences, settingsFor, spokenText } from '../src/plan.js';
import { setDuration, setNumber } from '../src/manifest-edit.js';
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
    assert.ok(keys.includes('goodbye_thanks') && keys.includes('tt_hook'));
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

test('a Kokoro line hashes the same whatever Chatterbox settings sit beside it', () => {
    const plain = lineHash('Hi.', settings);
    assert.equal(lineHash('Hi.', { ...settings, provider: 'kokoro', exaggeration: 0.9, ref: 'refs/a.wav', refHash: 'x' }), plain);
});

test('a Chatterbox line is regenerated when its emotion settings or its reference clip change', () => {
    const cb = { ...settings, provider: 'chatterbox', exaggeration: 0.6, cfgWeight: 0.5, seed: 1, refHash: 'r1' };
    const base = lineHash('Hi.', cb);
    assert.notEqual(base, lineHash('Hi.', settings));
    assert.notEqual(base, lineHash('Hi.', { ...cb, exaggeration: 0.7 }));
    assert.notEqual(base, lineHash('Hi.', { ...cb, cfgWeight: 0.4 }));
    assert.notEqual(base, lineHash('Hi.', { ...cb, refHash: 'r2' }));
    assert.notEqual(base, lineHash('Hi.', { ...cb, seed: 2 }));
});

test('a line may set its own exaggeration, over its speaker\'s', () => {
    const config = { voice: 'a', exaggeration: 0.5, cast: { mayor: { voice: 'm', exaggeration: 0.6 } } };
    const base = settingsFor(config, 'night', 'mayor');
    assert.equal(lineSettings(base, { key: 'k' }).exaggeration, 0.6);
    assert.equal(lineSettings(base, { key: 'k', exaggeration: 0.9 }).exaggeration, 0.9);
    assert.equal(lineSettings(base, { key: 'k', voice: 'z' }).voice, 'm');
});

test('a tempo of 1 changes no hash; another tempo, from the speaker or the line, regenerates the line', () => {
    const settings = { model: 'm', voice: 'a', speed: 1, audio: {}, pauses: {} };
    const base = lineHash('Hi.', settings);
    assert.equal(lineHash('Hi.', { ...settings, tempo: 1 }), base);
    assert.notEqual(lineHash('Hi.', { ...settings, tempo: 0.9 }), base);
    const config = { voice: 'a', cast: { mayor: { voice: 'm', tempo: 0.9 } } };
    const mayor = settingsFor(config, 'night', 'mayor');
    assert.equal(lineSettings(mayor, { key: 'k' }).tempo, 0.9);
    assert.equal(lineSettings(mayor, { key: 'k', tempo: 1.15, cfgWeight: 0.3 }).tempo, 1.15);
    assert.equal(lineSettings(mayor, { key: 'k', cfgWeight: 0.3 }).cfgWeight, 0.3);
});

test('setNumber adds a field before durationMs, then changes it in place, and keeps CRLF', () => {
    const text = '[\r\n  {"key": "a", "transcript": "Hi.", "durationMs": 900},\r\n  {"key": "b", "durationMs": 1}\r\n]\r\n';
    const added = setNumber(text, 'a', 'seed', 3);
    assert.equal(added, text.replace('"durationMs": 900', '"seed": 3, "durationMs": 900'));
    assert.equal(setNumber(added, 'a', 'seed', 4), text.replace('"durationMs": 900', '"seed": 4, "durationMs": 900'));
    assert.throws(() => setNumber(text, 'zz', 'seed', 1));
});
