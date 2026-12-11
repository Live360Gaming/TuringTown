// npm run voices | status | generate. See ../README.md.
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { AUDIO_ROOT, TOOL_ROOT, lists, readLines, transitionMaxSeconds } from './lists.js';
import { setDuration } from './manifest-edit.js';
import { mp3DurationMs } from './mp3.js';
import { lineHash, lineStatus, sentences, settingsFor, spokenText } from './plan.js';
import { finish } from './audio.js';
import * as provider from './provider-kokoro.js';

const CONFIG_PATH = join(TOOL_ROOT, 'voice.json');
const GENERATED_PATH = join(TOOL_ROOT, 'generated.json');
const OUT = join(TOOL_ROOT, 'out');
const TMP = join(OUT, 'tmp');
const TRANSITION_MARGIN_MS = 3000; // NarrationTests keeps this gap below TransitionMaxSeconds

const readJson = (path, fallback) => (existsSync(path) ? JSON.parse(readFileSync(path, 'utf8')) : fallback);
const config = () => readJson(CONFIG_PATH);
const html = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
const seconds = ms => (ms / 1000).toFixed(2) + ' s';

function writeGenerated(generated, lines) {
    const ordered = Object.fromEntries(lines.map(l => l.entry.key).filter(k => generated[k]).map(k => [k, generated[k]]));
    writeFileSync(GENERATED_PATH, JSON.stringify(ordered, null, 2) + '\n');
}

async function render(transcript, s, mp3Path) {
    mkdirSync(TMP, { recursive: true });
    mkdirSync(dirname(mp3Path), { recursive: true });
    const wav = join(TMP, 'line.wav');
    await provider.synthesize(sentences(spokenText(transcript, s.pronounce), s.pauses), s, wav);
    await finish(wav, mp3Path, s.audio);
    return mp3DurationMs(readFileSync(mp3Path));
}

function page(title, body) {
    return `<!DOCTYPE html><html><head><meta charset="utf-8"><title>${html(title)}</title><style>
body{font:15px/1.4 system-ui,sans-serif;margin:24px;max-width:1100px}table{border-collapse:collapse;width:100%}
td,th{border-bottom:1px solid #ddd;padding:8px;text-align:left;vertical-align:top}audio{width:260px}.warn{color:#b00}
</style></head><body><h1>${html(title)}</h1>${body}</body></html>\n`;
}

function parseArgs(argv) {
    const args = { only: null, all: false, voices: null, list: null, speed: null };
    const csv = v => v.split(',').map(k => k.trim()).filter(Boolean);
    for (let i = 0; i < argv.length; i++) {
        if (argv[i] === '--all') args.all = true;
        else if (argv[i] === '--only') args.only = csv(argv[++i]);
        else if (argv[i] === '--voices') args.voices = csv(argv[++i]);
        else if (argv[i] === '--list') args.list = argv[++i];
        else if (argv[i] === '--speed') args.speed = Number(argv[++i]);
        else throw new Error(`Unknown option ${argv[i]}`);
    }
    return args;
}

function status() {
    const c = config();
    const generated = readJson(GENERATED_PATH, {});
    const lines = readLines();
    let stale = 0;
    for (const { id } of lists()) {
        const s = settingsFor(c, id);
        console.log(`\n${id}: voice ${s.voice}, speed ${s.speed}`);
        for (const { entry } of lines.filter(l => l.listId === id)) {
            const state = lineStatus(entry, generated, settingsFor(c, id, entry.speaker));
            if (state !== 'current') stale++;
            console.log(`  ${state.padEnd(10)} ${entry.key}${entry.speaker ? ` (${entry.speaker})` : ''}`);
        }
    }
    console.log(`\n${lines.length} lines, ${stale} to generate.`);
}

async function generate(args) {
    const c = config();
    const generated = readJson(GENERATED_PATH, {});
    const lines = readLines();
    const known = new Set(lines.map(l => l.entry.key));
    for (const key of args.only ?? []) if (!known.has(key)) throw new Error(`Unknown narration key "${key}"`);

    const todo = lines.filter(({ listId, entry }) =>
        args.only ? args.only.includes(entry.key) : args.all || lineStatus(entry, generated, settingsFor(c, listId, entry.speaker)) !== 'current');
    if (!todo.length) {
        console.log('Every line is up to date.');
        return;
    }

    const limitMs = transitionMaxSeconds() * 1000 - TRANSITION_MARGIN_MS;
    const rows = [];
    const tooLong = [];
    for (const [i, { listId, listPath, entry }] of todo.entries()) {
        const s = settingsFor(c, listId, entry.speaker);
        process.stdout.write(`[${i + 1}/${todo.length}] ${entry.key} (${s.voice}) ... `);
        const mp3Path = join(AUDIO_ROOT, entry.file);
        const before = entry.durationMs;
        const durationMs = await render(entry.transcript, s, mp3Path);

        writeFileSync(listPath, setDuration(readFileSync(listPath, 'utf8'), entry.key, durationMs));
        generated[entry.key] = { transcript: entry.transcript, hash: lineHash(entry.transcript, s) };
        writeGenerated(generated, lines);

        const long = entry.category === 'transition' && durationMs > limitMs;
        if (long) tooLong.push(entry.key);
        console.log(`${seconds(durationMs)}${long ? '  TOO LONG for a transition' : ''}`);
        rows.push(`<tr><td><b>${html(entry.key)}</b><br>${html(listId)}, ${html(entry.category)}<br>${html(s.voice)} &times;${s.speed}</td>` +
            `<td>${html(entry.transcript)}</td>` +
            `<td>${seconds(before)} &rarr; <span class="${long ? 'warn' : ''}">${seconds(durationMs)}</span></td>` +
            `<td><audio controls preload="none" src="${html(relative(OUT, mp3Path).replaceAll('\\', '/'))}"></audio></td></tr>`);
    }
    rmSync(TMP, { recursive: true, force: true });

    const review = join(OUT, 'review.html');
    writeFileSync(review, page(`Narration review: ${todo.length} lines`,
        `<table><tr><th>Line</th><th>Transcript</th><th>Length</th><th>Clip</th></tr>${rows.join('')}</table>`));
    console.log(`\nListen: ${review}`);
    if (tooLong.length) {
        console.error(`\nA transition line must last at most ${seconds(limitMs)} (TransitionMaxSeconds minus 3 s): ` +
            `${tooLong.join(', ')}. Shorten the transcript or raise that list's "speed" in voice.json, then generate again.`);
        process.exitCode = 1;
    }
}

const DEFAULT_CANDIDATES = ['am_michael', 'am_fenrir', 'am_puck', 'am_onyx', 'bm_george', 'bm_fable', 'bm_lewis', 'af_heart', 'af_bella', 'bf_emma'];

/** Three lines of a list to judge a voice by: its first, its longest and its shortest. */
function samplesOf(lines) {
    const byLength = [...lines].sort((a, b) => a.transcript.length - b.transcript.length);
    return [...new Set([lines[0], byLength.at(-1), byLength[0]])];
}

async function voices(args) {
    const listId = args.list ?? 'night';
    const known = lists().map(l => l.id);
    if (!known.includes(listId)) throw new Error(`Unknown list "${listId}". Lists: ${known.join(', ')}`);
    const s = settingsFor(config(), listId);
    if (args.speed) s.speed = args.speed;
    const offered = await provider.voices(s);
    const candidates = args.voices ?? DEFAULT_CANDIDATES;
    for (const v of candidates) if (!offered.includes(v)) throw new Error(`Unknown voice "${v}". The model offers: ${offered.join(', ')}`);
    const samples = samplesOf(readLines().filter(l => l.listId === listId).map(l => l.entry));

    const dir = join(OUT, 'voices', listId);
    rmSync(dir, { recursive: true, force: true });
    const rows = [];
    for (const voice of candidates) {
        const cells = [];
        for (const entry of samples) {
            process.stdout.write(`${voice} ${entry.key} ... `);
            const ms = await render(entry.transcript, { ...s, voice }, join(dir, voice, `${entry.key}.mp3`));
            console.log(seconds(ms));
            cells.push(`<td><audio controls preload="none" src="${voice}/${entry.key}.mp3"></audio><br>${seconds(ms)}</td>`);
        }
        rows.push(`<tr><th>${html(voice)}</th>${cells.join('')}</tr>`);
    }
    rmSync(TMP, { recursive: true, force: true });
    const index = join(dir, 'index.html');
    writeFileSync(index, page(`Voices for ${listId} (speed ${s.speed})`,
        `<p>All voices: ${html(offered.join(', '))}</p><table><tr><th>Voice</th>${samples.map(e => `<th>${html(e.key)}</th>`).join('')}</tr>${rows.join('')}</table>`));
    console.log(`\nListen: ${index}\nThen set "voice" and "speed" under lists.${listId} in voice.json.`);
}

const [command, ...rest] = process.argv.slice(2);
const args = parseArgs(rest);
if (command === 'status') status();
else if (command === 'generate') await generate(args);
else if (command === 'voices') await voices(args);
else {
    console.error('Usage: node src/cli.js status | generate [--all] [--only key,...] | voices [--list id] [--voices a,b] [--speed n]');
    process.exitCode = 2;
}
