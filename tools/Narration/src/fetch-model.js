// Used by the Dockerfile (stage "speech"): puts the voice model in the package's own cache, checks it is the one the
// recorded lines were made with, and says one line, so an image whose voice cannot speak is never built.
import { createHash } from 'node:crypto';
import { createReadStream, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { env } from '@huggingface/transformers';
import { TOOL_ROOT } from './lists.js';
import { finish } from './audio.js';
import { mp3DurationMs } from './mp3.js';
import { sentences, settingsFor } from './plan.js';
import * as provider from './provider-kokoro.js';

const SHA256 = '8fbea51ea711f2af382e88c833d9e288c6dc82ce5e98421ea61c058ce21a34cb';

const settings = settingsFor(JSON.parse(readFileSync(join(TOOL_ROOT, 'voice.json'), 'utf8')), 'shout-out');
const wav = join(tmpdir(), 'check.wav');
const mp3 = join(tmpdir(), 'check.mp3');
await provider.synthesize(sentences('Testing the voice. One, two, three.'), settings, wav);
await finish(wav, mp3, settings.audio);
const ms = mp3DurationMs(readFileSync(mp3));
rmSync(wav);
rmSync(mp3);

const hash = createHash('sha256');
for await (const chunk of createReadStream(join(env.cacheDir, settings.model, 'onnx', 'model.onnx'))) hash.update(chunk);
const got = hash.digest('hex');
if (got !== SHA256) throw new Error(`The voice model is not the expected one: ${got}`);
if (!(ms > 1000)) throw new Error(`The test line lasts only ${ms} ms`);
console.log(`The voice works: ${ms} ms of speech.`);
