// The Chatterbox voice model (Resemble AI, MIT): an emotive voice with an "exaggeration" control, cloned from a short
// reference clip of the character (refs/<name>.wav, made from their Kokoro voice by `npm run refs`). It is a Python
// model, so it runs in py/chatterbox_worker.py, started once and kept loaded; see py/requirements.txt for its setup.
// Same interface as provider-kokoro.js. Too slow for live speech, so serve.js never uses it.
import { spawn } from 'node:child_process';
import { existsSync, readFileSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { TOOL_ROOT } from './lists.js';
import { joinParts, writeWav } from './wav.js';

const PYTHON = join(TOOL_ROOT, 'py', '.venv', 'bin', 'python');
const WORKER = join(TOOL_ROOT, 'py', 'chatterbox_worker.py');

let worker = null;

function start() {
    if (!existsSync(PYTHON)) {
        throw new Error(`Chatterbox is not installed: ${PYTHON} is missing. In WSL, from tools/Narration: ` +
            'python3 -m venv py/.venv && py/.venv/bin/pip install -r py/requirements.txt');
    }
    const child = spawn(PYTHON, [WORKER], { stdio: ['pipe', 'pipe', 'inherit'] });
    const waiting = [];
    let failed = null;
    const fail = error => {
        failed = error;
        while (waiting.length) waiting.shift().reject(error);
    };
    createInterface({ input: child.stdout }).on('line', line => {
        let reply;
        try {
            reply = JSON.parse(line);
        } catch {
            return; // not one of ours
        }
        if (reply.fatal) fail(new Error(`Chatterbox failed to start: ${reply.error}`));
        else waiting.shift()?.resolve(reply);
    });
    child.on('exit', code => fail(new Error(`Chatterbox worker exited (${code})`)));

    const next = () => new Promise((res, rej) => (failed ? rej(failed) : waiting.push({ resolve: res, reject: rej })));
    const ready = next();
    let queue = ready;
    return {
        ready,
        stop: () => child.stdin.end(),
        ask(request) {
            const reply = queue.then(() => {
                const answer = next();
                child.stdin.write(JSON.stringify(request) + '\n');
                return answer;
            });
            queue = reply.catch(() => {});
            return reply;
        },
    };
}

function getWorker() {
    worker ??= start();
    return worker;
}

/** Ends the worker (it holds the process open while it lives). */
export function stop() {
    worker?.stop();
    worker = null;
}

/** The reference clip of a line's settings, as an absolute path (`ref` is relative to tools/Narration). */
export function refPath(settings) {
    if (!settings.ref) throw new Error('A Chatterbox line needs a "ref" (its character\'s reference clip) in voice.json');
    return resolve(TOOL_ROOT, settings.ref);
}

/** Chatterbox has no preset voices: each character's voice is its reference clip. */
export async function voices() {
    await getWorker().ready;
    return [];
}

/**
 * Speaks the line in one go (Chatterbox phrases across sentences on its own, and a whole line keeps its emotion), so
 * the parts' pauses are not used; writes one WAV file at `wavPath`.
 */
export async function synthesize(parts, settings, wavPath) {
    const ref = refPath(settings);
    if (!existsSync(ref)) throw new Error(`Reference clip ${ref} is missing: run npm run refs`);
    const w = getWorker();
    await w.ready;
    const raw = `${wavPath}.f32`;
    const reply = await w.ask({
        text: parts.map(p => p.text).join(' '),
        ref,
        exaggeration: settings.exaggeration ?? 0.5,
        cfgWeight: settings.cfgWeight ?? 0.5,
        temperature: settings.temperature ?? 0.8,
        seed: settings.seed ?? 1,
        out: raw,
    });
    if (!reply.ok) throw new Error(`Chatterbox: ${reply.error}`);
    const bytes = readFileSync(raw);
    rmSync(raw, { force: true });
    // A copy: a Buffer may sit in a shared pool at an offset a Float32Array cannot start at.
    const samples = new Float32Array(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.length));
    writeWav(wavPath, joinParts([{ samples, pauseMs: 0 }], reply.rate, settings.audio.trimThresholdDb ?? -50), reply.rate);
}
