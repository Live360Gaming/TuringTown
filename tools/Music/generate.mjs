// Composes the music between games (the scoreboard and each game's results): an original swing loop in C, 16 bars at
// 120 beats a minute (32 s), made from sine waves and noise with no samples and no dependencies. Needs ffmpeg.
//
//   node tools/Music/generate.mjs [out.mp3]
//
// Everything is written into a ring of exactly 16 bars, so a note that rings past the end carries on at the start and the
// loop has no seam. The dice are seeded: the same script always gives the same file.
import {spawnSync} from 'node:child_process';
import {dirname, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

const RATE = 44100;
const BEAT = RATE / 2;
const BARS = 16;
const LENGTH = BARS * 4 * BEAT;
const TAU = 2 * Math.PI;
const LUFS = -15;

const left = new Float64Array(LENGTH);
const right = new Float64Array(LENGTH);
const send = new Float64Array(LENGTH); // what goes to the room echo

let seed = 20261227;
const dice = () => {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 2 ** 32;
};

/** Beat position -> sample, with the off-beat eighths late (swing: 0.5 becomes 0.62). */
const at = beat => {
    const whole = Math.floor(beat);
    const part = beat - whole;
    return Math.round((whole + (part < 0.5 ? part * 1.24 : 0.62 + (part - 0.5) * 0.76)) * BEAT);
};

/** Adds `seconds` of `wave(t)` at `start`, wrapping round the end. pan -1..1, echo 0..1. */
function play(start, seconds, wave, {gain = 1, pan = 0, echo = 0} = {}) {
    const l = gain * Math.cos((pan + 1) * Math.PI / 4), r = gain * Math.sin((pan + 1) * Math.PI / 4);
    const n = Math.floor(seconds * RATE);
    const fade = 0.01 * RATE;
    for (let i = 0; i < n; i++) {
        const v = wave(i / RATE) * Math.min(1, (n - i) / fade);
        const j = (start + i) % LENGTH;
        left[j] += v * l;
        right[j] += v * r;
        send[j] += v * gain * echo;
    }
}

const hz = midi => 440 * 2 ** ((midi - 69) / 12);
const attack = (t, s) => Math.min(1, t / s);

// ---- the band

const marimba = (beat, midi, gain = 1, pan = 0.2) => {
    const f = hz(midi);
    play(at(beat), 1.1, t => attack(t, 0.002) * (Math.sin(TAU * f * t) * Math.exp(-t * 5)
        + 0.28 * Math.sin(TAU * f * 4 * t) * Math.exp(-t * 16) + 0.06 * Math.sin(TAU * f * 9.2 * t) * Math.exp(-t * 45)), {gain: 0.42 * gain, pan, echo: 0.35});
};
const bass = (beat, midi, beats = 0.9) => {
    const f = hz(midi), s = beats * 0.5;
    play(at(beat), s + 0.08, t => attack(t, 0.006) * Math.exp(-t * 2.2) * (t > s ? Math.max(0, 1 - (t - s) / 0.08) : 1)
        * (Math.sin(TAU * f * t) + 0.42 * Math.sin(TAU * 2 * f * t) + 0.16 * Math.sin(TAU * 3 * f * t)), {gain: 0.3});
};
const stab = (beat, notes, gain = 1) => notes.forEach((midi, i) => {
    const f = hz(midi);
    play(at(beat), 0.26, t => attack(t, 0.008) * Math.exp(-t * 9)
        * (Math.sin(TAU * f * t) + 0.35 * Math.sin(TAU * 2 * f * t) + 0.15 * Math.sin(TAU * 3 * f * t)), {gain: 0.2 * gain, pan: -0.45 + i * 0.12, echo: 0.3});
});
const kick = beat => play(at(beat), 0.22, t => attack(t, 0.002) * Math.sin(TAU * (52 * t + 3.2 * (1 - Math.exp(-t * 28)))) * Math.exp(-t * 15), {gain: 0.45});

/** Noise through a band-pass centred on `f` Hz. */
const noise = (f, q) => {
    const w = TAU * f / RATE, alpha = Math.sin(w) / (2 * q), a0 = 1 + alpha;
    let x1 = 0, x2 = 0, y1 = 0, y2 = 0;
    return () => {
        const x = dice() * 2 - 1;
        const y = (alpha * (x - x2) + 2 * Math.cos(w) * y1 - (1 - alpha) * y2) / a0;
        [x2, x1, y2, y1] = [x1, x, y1, y];
        return y;
    };
};
const snap = beat => {
    const hiss = noise(2100, 2.2);
    play(at(beat), 0.12, t => attack(t, 0.001) * hiss() * Math.exp(-t * 42), {gain: 1.5, pan: -0.15, echo: 0.5});
};
const brush = (beat, gain) => {
    const hiss = noise(6800, 0.9);
    play(at(beat), 0.07, t => attack(t, 0.003) * hiss() * Math.exp(-t * 60), {gain: 0.5 * gain, pan: 0.35});
};

// ---- the tune

const CHORDS = {
    C: [36, [64, 67, 69, 74]], Am: [33, [60, 64, 67, 71]], F: [29, [60, 64, 65, 69]], G: [31, [59, 62, 65, 69]],
    E7: [28, [59, 62, 64, 68]], Fm: [29, [60, 62, 65, 68]], Em: [28, [59, 62, 67, 71]], A7: [33, [61, 64, 67, 71]], Dm: [26, [60, 62, 65, 69]],
};
const SONG = ['C', 'Am', 'F', 'G', 'C', 'E7', 'F', 'G', 'F', 'Fm', 'Em', 'A7', 'Dm', 'G', 'C', 'G'];
const THIRD = {C: 4, Am: 3, F: 4, G: 4, E7: 4, Fm: 3, Em: 3, A7: 4, Dm: 3};

// Per bar: [beat, note]. The hook comes three times, each with its own answer.
const HOOK = [[0, 76], [0.5, 79], [1.5, 81], [2.5, 79], [3, 76]];
const TUNE = [
    HOOK, [[0.5, 72], [1, 74], [1.5, 76], [3, 72]], [[0, 77], [0.5, 81], [1.5, 84], [2.5, 81]], [[0, 79], [1, 77], [1.5, 74], [2.5, 71]],
    HOOK, [[0.5, 76], [1, 80], [1.5, 83], [2.5, 80]], [[0, 81], [1, 79], [1.5, 77], [2.5, 76]], [[0, 74], [0.5, 76], [1, 77], [1.5, 79], [3, 83]],
    [[0, 84], [1.5, 81], [2, 77], [3, 81]], [[0, 80], [1.5, 77], [2, 74]], [[0, 79], [1.5, 76], [2, 71], [3, 76]], [[0, 73], [0.5, 76], [1.5, 79], [3, 81]],
    [[0, 77], [0.5, 77], [1.5, 74], [2.5, 77]], [[0, 79], [0.5, 77], [1.5, 74], [2.5, 71]], [[0, 72], [0.5, 76], [1, 79], [2, 84]], [[1, 79], [1.5, 79], [2.5, 81], [3, 83]],
];

SONG.forEach((name, bar) => {
    const [root, notes] = CHORDS[name];
    const next = CHORDS[SONG[(bar + 1) % BARS]][0];
    const b = bar * 4;
    // Root, third, fifth, then a step into the next bar's root.
    [root, root + THIRD[name], root + 7, next + (next > root ? -1 : 1)].forEach((midi, i) => bass(b + i, midi + (midi < 31 ? 12 : 0)));
    stab(b + 0.5, notes);
    stab(b + 2.5, notes, 0.85);
    if (bar % 4 === 3) stab(b + 3.5, notes, 0.7);
    kick(b);
    kick(b + 2);
    if (bar % 2) kick(b + 2.5);
    snap(b + 1);
    snap(b + 3);
    for (let i = 0; i < 8; i++) brush(b + i / 2, i % 2 ? 1 : 0.6);
    TUNE[bar].forEach(([beat, midi], i) => {
        marimba(b + beat, midi, i ? 0.9 : 1);
        // A soft second marimba an octave down fills out the middle eight.
        if (bar >= 8 && bar < 12) marimba(b + beat, midi - 12, 0.5, -0.3);
    });
});

// A small room: four echoes that feed back, run round the ring twice so its start already carries the end's echo.
[[1557, left], [1617, right], [1491, left], [1277, right]].forEach(([delay, out]) => {
    const line = new Float64Array(delay);
    let low = 0;
    for (let i = 0; i < 2 * LENGTH; i++) {
        const k = i % delay, j = i % LENGTH;
        low = line[k] * 0.6 + low * 0.4;
        if (i >= LENGTH) out[j] += line[k] * 0.16;
        line[k] = send[j] + low * 0.76;
    }
});

// ---- out

/** 16-bit samples at `gain`, with loud peaks rounded off instead of cut. */
function pcm(gain) {
    const buffer = Buffer.alloc(LENGTH * 4);
    const soft = v => {
        const x = Math.abs(v), knee = 0.6, top = 0.86;
        return Math.sign(v) * (x < knee ? x : knee + (top - knee) * Math.tanh((x - knee) / (top - knee)));
    };
    for (let i = 0; i < LENGTH; i++) {
        buffer.writeInt16LE(Math.round(soft(left[i] * gain) * 32767), i * 4);
        buffer.writeInt16LE(Math.round(soft(right[i] * gain) * 32767), i * 4 + 2);
    }
    return buffer;
}

function ffmpeg(input, args) {
    const run = spawnSync('ffmpeg', ['-hide_banner', '-y', '-f', 's16le', '-ar', String(RATE), '-ac', '2', '-i', '-', ...args], {input, maxBuffer: 1 << 28});
    if (run.status !== 0) throw new Error(run.error?.message ?? run.stderr.toString());
    return run.stderr.toString();
}
const loudness = buffer => Number(/Integrated loudness:\s+I:\s+(-?[\d.]+)/.exec(ffmpeg(buffer, ['-af', 'ebur128', '-f', 'null', '-']))[1]);

let gain = 0.8;
for (let i = 0; i < 4; i++) gain *= 10 ** ((LUFS - loudness(pcm(gain))) / 20);

const here = dirname(fileURLToPath(import.meta.url));
const out = resolve(process.argv[2] ?? `${here}/../../game/public/audio/shared/music/between_games.mp3`);
const samples = pcm(gain);
ffmpeg(samples, ['-c:a', 'libmp3lame', '-b:a', '192k', '-metadata', 'title=Between games', out]);
console.log(`${out}: ${LENGTH / RATE} s, ${loudness(samples)} LUFS, gain ${gain.toFixed(2)}`);
