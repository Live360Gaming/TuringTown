// npm run voices | status | generate | takes | pick | refs | compare. See ../README.md.
import { createHash } from 'node:crypto';
import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { AUDIO_ROOT, TOOL_ROOT, lists, readLines, transitionMaxSeconds } from './lists.js';
import { setDuration, setNumber } from './manifest-edit.js';
import { mp3DurationMs } from './mp3.js';
import { lineHash, lineSettings, lineStatus, sentences, settingsFor, spokenText } from './plan.js';
import { finish, importRef } from './audio.js';
import * as kokoro from './provider-kokoro.js';

// Chatterbox is loaded only when a line uses it, so a Kokoro-only run never needs its Python setup.
let chatterbox = null;
async function providerFor(s) {
    if (!s.provider || s.provider === 'kokoro') return kokoro;
    if (s.provider !== 'chatterbox') throw new Error(`Unknown provider "${s.provider}" in voice.json`);
    chatterbox ??= await import('./provider-chatterbox.js');
    return chatterbox;
}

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

/** The reference clip's hash, so a new clip marks its character's Chatterbox lines for regeneration. */
function refHash(s) {
    const path = join(TOOL_ROOT, s.ref ?? '');
    return s.ref && existsSync(path) ? createHash('sha256').update(readFileSync(path)).digest('hex').slice(0, 16) : 'missing';
}

/** Everything one line is generated with: its list's and speaker's settings, its own, and its reference clip. */
function settingsOf(c, listId, entry) {
    const s = lineSettings(settingsFor(c, listId, entry.speaker), entry);
    return s.provider && s.provider !== 'kokoro' ? { ...s, refHash: refHash(s) } : s;
}

const describe = s => (s.provider && s.provider !== 'kokoro'
    ? `${s.provider} ${s.ref} x${s.exaggeration ?? 0.5}`
    : `${s.voice} ×${s.speed}`) + (s.tempo && s.tempo !== 1 ? ` tempo ${s.tempo}` : '');

async function render(transcript, s, mp3Path) {
    mkdirSync(TMP, { recursive: true });
    mkdirSync(dirname(mp3Path), { recursive: true });
    const wav = join(TMP, 'line.wav');
    const provider = await providerFor(s);
    await provider.synthesize(sentences(spokenText(transcript, s.pronounce), s.pauses), s, wav);
    await finish(wav, mp3Path, s.audio, s.tempo);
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
        else if (argv[i] === '--levels') args.levels = csv(argv[++i]).map(Number);
        else if (argv[i] === '--cast') args.cast = csv(argv[++i]);
        else if (argv[i] === '--count') args.count = Number(argv[++i]);
        else if (argv[i] === '--from') args.from = argv[++i];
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
            const state = lineStatus(entry, generated, settingsOf(c, id, entry));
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
        args.only ? args.only.includes(entry.key) : args.all || lineStatus(entry, generated, settingsOf(c, listId, entry)) !== 'current');
    if (!todo.length) {
        console.log('Every line is up to date.');
        return;
    }

    const limitMs = transitionMaxSeconds() * 1000 - TRANSITION_MARGIN_MS;
    const rows = [];
    const tooLong = [];
    for (const [i, { listId, listPath, entry }] of todo.entries()) {
        const s = settingsOf(c, listId, entry);
        process.stdout.write(`[${i + 1}/${todo.length}] ${entry.key} (${describe(s)}) ... `);
        const mp3Path = join(AUDIO_ROOT, entry.file);
        const before = entry.durationMs;
        const durationMs = await render(entry.transcript, s, mp3Path);

        writeFileSync(listPath, setDuration(readFileSync(listPath, 'utf8'), entry.key, durationMs));
        generated[entry.key] = { transcript: entry.transcript, hash: lineHash(entry.transcript, s) };
        writeGenerated(generated, lines);

        const long = entry.category === 'transition' && durationMs > limitMs;
        if (long) tooLong.push(entry.key);
        console.log(`${seconds(durationMs)}${long ? '  TOO LONG for a transition' : ''}`);
        rows.push(`<tr><td><b>${html(entry.key)}</b><br>${html(listId)}, ${html(entry.category)}<br>${html(describe(s))}</td>` +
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

/** refs/<name>.wav from the recordings in `folder`, one per name; a name with no recording keeps its clip. */
async function importRefs(c, names, folder) {
    if (!existsSync(folder)) throw new Error(`No folder ${folder}`);
    const files = readdirSync(folder);
    for (const name of names) {
        const found = files.filter(f => f.toLowerCase().replace(/\.[^.]+$/, '') === name);
        if (found.length > 1) throw new Error(`More than one recording for ${name} in ${folder}: ${found.join(', ')}`);
        if (!found.length) {
            console.log(`${name}: no recording, kept its clip`);
            continue;
        }
        const path = join(TOOL_ROOT, 'refs', `${name}.wav`);
        mkdirSync(dirname(path), { recursive: true });
        await importRef(join(folder, found[0]), path, c.audio);
        const secondsLong = (statSync(path).size - 44) / 2 / 24000;
        const note = secondsLong < 8 ? '  SHORT: 10 to 20 s clones better' : '';
        console.log(`${name}: ${found[0]} -> ${relative(TOOL_ROOT, path)} (${secondsLong.toFixed(1)} s)${note}`);
    }
}

const TAKES = join(OUT, 'takes');
const TAKES_INDEX = join(TAKES, 'takes.json');

/**
 * out/takes: `--count` versions (3 by default, one seed each) of every Chatterbox line that needs generating, or of the
 * lines named with --only, to pick the best by ear with `npm run pick`. A Kokoro line sounds the same every time.
 */
async function takes(args) {
    const c = config();
    const generated = readJson(GENERATED_PATH, {});
    const lines = readLines();
    const known = new Set(lines.map(l => l.entry.key));
    for (const key of args.only ?? []) if (!known.has(key)) throw new Error(`Unknown narration key "${key}"`);
    const count = args.count ?? 3;
    if (!Number.isInteger(count) || count < 2 || count > 8) throw new Error('--count must be 2 to 8');

    const todo = lines.filter(({ listId, entry }) => {
        const s = settingsOf(c, listId, entry);
        if (s.provider !== 'chatterbox') return false;
        return args.only ? args.only.includes(entry.key) : lineStatus(entry, generated, s) !== 'current';
    });
    if (!todo.length) {
        console.log('No Chatterbox line to take: every one is current. Name some with --only key,key.');
        return;
    }

    rmSync(TAKES, { recursive: true, force: true });
    const made = {};
    const rows = [];
    for (const [i, { listId, entry }] of todo.entries()) {
        const s = settingsOf(c, listId, entry);
        const first = s.seed ?? 1;
        const cells = [];
        made[entry.key] = {};
        for (let seed = first; seed < first + count; seed++) {
            process.stdout.write(`[${i + 1}/${todo.length}] ${entry.key} take ${seed} ... `);
            const take = { ...s, seed };
            const ms = await render(entry.transcript, take, join(TAKES, entry.key, `seed-${seed}.mp3`));
            made[entry.key][seed] = lineHash(entry.transcript, take);
            console.log(seconds(ms));
            cells.push(`<td><audio controls preload="none" src="${html(entry.key)}/seed-${seed}.mp3"></audio><br>` +
                `<code>${html(entry.key)}=${seed}</code> ${seconds(ms)}</td>`);
        }
        rows.push(`<tr><td><b>${html(entry.key)}</b><br>${html(describe(s))}</td><td>${html(entry.transcript)}</td>${cells.join('')}</tr>`);
        writeFileSync(TAKES_INDEX, JSON.stringify(made, null, 2) + '\n');
    }
    rmSync(TMP, { recursive: true, force: true });

    const index = join(TAKES, 'index.html');
    writeFileSync(index, page(`Takes: ${todo.length} lines`,
        '<p>Pick the best take of each line, then run <code>npm run pick -- key=seed key=seed ...</code> ' +
        '(the codes under each clip).</p>' +
        `<table><tr><th>Line</th><th>Transcript</th><th colspan="${count}">Takes</th></tr>${rows.join('')}</table>`));
    console.log(`\nListen: ${index}\nThen: npm run pick -- key=seed key=seed ...`);
}

/**
 * Puts each picked take (`key=seed`) in the game: copies its clip, writes the seed on the line (so it regenerates the
 * same take) and its durationMs, and records it as current. A take made with other text or settings is refused.
 */
function pick(specs) {
    if (!specs.length) throw new Error('Usage: npm run pick -- key=seed [key=seed ...]');
    const c = config();
    const generated = readJson(GENERATED_PATH, {});
    const lines = readLines();
    const made = readJson(TAKES_INDEX, {});
    for (const spec of specs) {
        const [key, seedText] = spec.split('=');
        const seed = Number(seedText);
        const line = lines.find(l => l.entry.key === key);
        if (!line) throw new Error(`Unknown narration key "${key}"`);
        if (!Number.isInteger(seed)) throw new Error(`"${spec}" is not key=seed`);
        const take = join(TAKES, key, `seed-${seed}.mp3`);
        const entry = { ...line.entry, seed };
        const hash = lineHash(entry.transcript, settingsOf(c, line.listId, entry));
        if (!existsSync(take) || made[key]?.[seed] !== hash) {
            throw new Error(`No current take ${spec}: its text or settings changed, or it was never made. Run npm run takes.`);
        }
        const mp3Path = join(AUDIO_ROOT, entry.file);
        mkdirSync(dirname(mp3Path), { recursive: true });
        copyFileSync(take, mp3Path);
        const text = setNumber(readFileSync(line.listPath, 'utf8'), key, 'seed', seed);
        writeFileSync(line.listPath, setDuration(text, key, mp3DurationMs(readFileSync(mp3Path))));
        generated[key] = { transcript: entry.transcript, hash };
        writeGenerated(generated, lines);
        console.log(`${key}: take ${seed}`);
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
    const offered = await kokoro.voices(s);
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

// What each character says for their reference clip: about 12 seconds, lively but not shouted, so Chatterbox has
// their voice and manner to clone and the emotion comes from "exaggeration".
const REF_TEXT = 'Good evening, everyone, and welcome back to town. Tonight we have games, we have surprises, and we ' +
    'have at least one person who is not who they say they are. So grab your phones, find a comfy seat, and let us ' +
    'see who you can really trust.';

/**
 * refs/<name>.wav for each cast member (or --cast a,b), in their Kokoro voice. Existing clips are kept unless --all.
 * With --from <folder>, each is made from a recording there named after the character (announcer.m4a, mayor.wav, ...)
 * instead, replacing the clip.
 */
async function refs(args) {
    const c = config();
    const names = args.cast ?? Object.keys(c.cast ?? {});
    if (args.from) return importRefs(c, names, args.from);
    for (const name of names) {
        const s = { ...settingsFor(c, undefined, name), provider: 'kokoro' };
        const path = join(TOOL_ROOT, 'refs', `${name}.wav`);
        if (existsSync(path) && !args.all) {
            console.log(`${name}: kept ${relative(TOOL_ROOT, path)} (--all to make it again)`);
            continue;
        }
        mkdirSync(dirname(path), { recursive: true });
        process.stdout.write(`${name} (${s.voice} ×${s.speed}) ... `);
        await kokoro.synthesize(sentences(spokenText(REF_TEXT, s.pronounce), s.pauses), s, path);
        console.log(relative(TOOL_ROOT, path));
    }
}

/** Four lines to judge a character by: their shortest, their longest and two between. */
function compareSamples(entries) {
    const byLength = [...entries].sort((a, b) => a.transcript.length - b.transcript.length);
    const pick = [0, Math.floor(byLength.length / 3), Math.floor((2 * byLength.length) / 3), byLength.length - 1];
    return [...new Set(pick.map(i => byLength[i]).filter(Boolean))];
}

/**
 * out/compare/index.html: for each cast member, four of their lines as the game has them now (Kokoro) beside
 * Chatterbox at a few exaggeration levels (--levels 0.35,0.6,0.9), from their reference clip.
 */
async function compare(args) {
    const c = config();
    const levels = args.levels ?? [0.35, 0.6, 0.9];
    const names = args.cast ?? Object.keys(c.cast ?? {});
    const lines = readLines();
    const dir = join(OUT, 'compare');
    rmSync(dir, { recursive: true, force: true });
    const sections = [];
    for (const name of names) {
        // The announcer also says every line that names no speaker.
        const theirs = lines.filter(l => (l.entry.speaker ?? 'announcer') === name).map(l => l.entry);
        const base = settingsFor(c, undefined, name);
        const ref = base.ref ?? `refs/${name}.wav`;
        const rows = [];
        for (const entry of compareSamples(theirs)) {
            const cells = [];
            const now = join(dir, name, `${entry.key}-kokoro.mp3`);
            mkdirSync(dirname(now), { recursive: true });
            // A line added since the last generate has no clip yet.
            if (existsSync(join(AUDIO_ROOT, entry.file))) {
                copyFileSync(join(AUDIO_ROOT, entry.file), now);
                cells.push(`<td><audio controls preload="none" src="${name}/${entry.key}-kokoro.mp3"></audio></td>`);
            } else cells.push('<td>(new line, no clip yet)</td>');
            for (const level of levels) {
                const file = `${entry.key}-x${level}.mp3`;
                process.stdout.write(`${name} ${entry.key} x${level} ... `);
                const s = { ...base, provider: 'chatterbox', ref, exaggeration: level };
                const ms = await render(entry.transcript, s, join(dir, name, file));
                console.log(seconds(ms));
                cells.push(`<td><audio controls preload="none" src="${name}/${file}"></audio><br>${seconds(ms)}</td>`);
            }
            rows.push(`<tr><td><b>${html(entry.key)}</b><br>${html(entry.transcript)}</td>${cells.join('')}</tr>`);
        }
        sections.push(`<h2>${html(name)}</h2><p>Reference: ${html(ref)}, cfgWeight ${base.cfgWeight ?? 0.5}</p>` +
            `<table><tr><th>Line</th><th>Now (Kokoro)</th>${levels.map(l => `<th>Chatterbox x${l}</th>`).join('')}</tr>${rows.join('')}</table>`);
    }
    rmSync(TMP, { recursive: true, force: true });
    const index = join(dir, 'index.html');
    writeFileSync(index, page('Kokoro or Chatterbox', sections.join('')));
    console.log(`\nListen: ${index}\nThen set "provider", "exaggeration" and "cfgWeight" per cast member in voice.json.`);
}

const [command, ...rest] = process.argv.slice(2);
const args = command === 'pick' ? {} : parseArgs(rest);
try {
    if (command === 'status') status();
    else if (command === 'generate') await generate(args);
    else if (command === 'takes') await takes(args);
    else if (command === 'pick') pick(rest);
    else if (command === 'voices') await voices(args);
    else if (command === 'refs') await refs(args);
    else if (command === 'compare') await compare(args);
    else {
        console.error('Usage: node src/cli.js status | generate [--all] [--only key,...] | voices [--list id] [--voices a,b] [--speed n]' +
            ' | takes [--only key,...] [--count 3] | pick key=seed ... | refs [--cast a,b] [--all | --from folder] | compare [--cast a,b] [--levels 0.35,0.6,0.9]');
        process.exitCode = 2;
    }
} catch (error) {
    // Printed here: a thrown error would reach the phonemizer's own handler, which buries it under its minified source.
    console.error(`Error: ${error.message}`);
    process.exitCode = 1;
} finally {
    chatterbox?.stop();
}
