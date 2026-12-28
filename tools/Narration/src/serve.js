// npm run serve: reads text aloud for the game server while a game runs (Speech:Provider=Kokoro; see ../README.md).
// The same model, voice and loudness as the recorded lines: POST /speak {"text": "..."} answers with the MP3 and its
// length in the X-Duration-Ms header. One clip at a time (one model); the game server asks one question ahead.
import { createServer } from 'node:http';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { TOOL_ROOT } from './lists.js';
import { mp3DurationMs } from './mp3.js';
import { sentences, settingsFor, spokenText } from './plan.js';
import { finish } from './audio.js';
// Always Kokoro, whatever voice.json's "provider" says: Chatterbox takes far longer than a question may wait.
import * as provider from './provider-kokoro.js';

const PORT = Number(process.env.PORT ?? 5301);
const HOST = process.env.HOST ?? '127.0.0.1';
const LIST = process.env.LIST ?? 'shout-out'; // whose voice.json settings read the text
const MAX_TEXT = 400;
// Not under the tool: in the image that folder is read-only.
const TMP = mkdtempSync(join(tmpdir(), 'speech-'));

let queue = Promise.resolve();
let n = 0;

async function speak(text) {
    const s = settingsFor(JSON.parse(readFileSync(join(TOOL_ROOT, 'voice.json'), 'utf8')), LIST);
    const id = ++n;
    const wav = join(TMP, `${id}.wav`);
    const mp3 = join(TMP, `${id}.mp3`);
    try {
        await provider.synthesize(sentences(spokenText(text, s.pronounce), s.pauses), s, wav);
        await finish(wav, mp3, s.audio);
        const bytes = readFileSync(mp3);
        return { bytes, ms: mp3DurationMs(bytes) };
    } finally {
        rmSync(wav, { force: true });
        rmSync(mp3, { force: true });
    }
}

function readBody(req) {
    return new Promise((resolve, reject) => {
        let body = '';
        req.setEncoding('utf8');
        req.on('data', chunk => {
            body += chunk;
            if (body.length > 10000) req.destroy();
        });
        req.on('end', () => resolve(body));
        req.on('error', reject);
    });
}

const server = createServer(async (req, res) => {
    if (req.method !== 'POST' || req.url !== '/speak') {
        res.writeHead(404).end();
        return;
    }
    try {
        const { text } = JSON.parse(await readBody(req));
        if (typeof text !== 'string' || !text.trim() || text.length > MAX_TEXT) {
            res.writeHead(400).end();
            return;
        }
        const started = Date.now();
        const job = queue.then(() => speak(text.trim()));
        queue = job.catch(() => {});
        const { bytes, ms } = await job;
        console.log(`${ms} ms of speech in ${Date.now() - started} ms: ${text.slice(0, 60)}`);
        res.writeHead(200, { 'Content-Type': 'audio/mpeg', 'Content-Length': bytes.length, 'X-Duration-Ms': String(ms) }).end(bytes);
    } catch (err) {
        console.error(err);
        if (!res.headersSent) res.writeHead(500).end();
    }
});

// Load the model before the first request, so the first question is not late.
provider.voices(settingsFor(JSON.parse(readFileSync(join(TOOL_ROOT, 'voice.json'), 'utf8')), LIST))
    .then(() => server.listen(PORT, HOST, () => console.log(`Speech service on http://${HOST}:${PORT} (voice of "${LIST}")`)));
