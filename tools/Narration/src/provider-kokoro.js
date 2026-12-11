// The only file that knows the voice model. Another model (one that clones a voice, say) would be a second provider
// with the same synthesize(parts, settings, wavPath) and a "provider" field in voice.json to pick it.
import { writeFileSync } from 'node:fs';
import { KokoroTTS } from 'kokoro-js';

let loading = null;
let loadedFor = '';

// Kept around each sentence when its own silence is trimmed, so soft first and last sounds are not cut.
const MARGIN_MS = 30;

async function model(settings) {
    const id = `${settings.model}|${settings.dtype}`;
    if (!loading || loadedFor !== id) {
        loadedFor = id;
        loading = KokoroTTS.from_pretrained(settings.model, { dtype: settings.dtype, device: 'cpu' });
    }
    return loading;
}

/** The voices the model offers. */
export async function voices(settings) {
    return Object.keys((await model(settings)).voices);
}

/** The samples without the silence at both ends (below the threshold, in dBFS), keeping a short margin. */
function trimmed(samples, rate, thresholdDb) {
    const floor = 10 ** (thresholdDb / 20);
    let start = 0;
    let end = samples.length;
    while (start < end && Math.abs(samples[start]) < floor) start++;
    while (end > start && Math.abs(samples[end - 1]) < floor) end--;
    const margin = Math.round((rate * MARGIN_MS) / 1000);
    return samples.subarray(Math.max(0, start - margin), Math.min(samples.length, end + margin));
}

function writeWav(path, samples, rate) {
    const data = Buffer.alloc(samples.length * 2);
    samples.forEach((s, i) => data.writeInt16LE(Math.round(Math.max(-1, Math.min(1, s)) * 32767), i * 2));
    const header = Buffer.alloc(44);
    header.write('RIFF', 0);
    header.writeUInt32LE(36 + data.length, 4);
    header.write('WAVEfmt ', 8);
    header.writeUInt32LE(16, 16);
    header.writeUInt16LE(1, 20); // PCM
    header.writeUInt16LE(1, 22); // mono
    header.writeUInt32LE(rate, 24);
    header.writeUInt32LE(rate * 2, 28);
    header.writeUInt16LE(2, 32);
    header.writeUInt16LE(16, 34);
    header.write('data', 36);
    header.writeUInt32LE(data.length, 40);
    writeFileSync(path, Buffer.concat([header, data]));
}

/**
 * Speaks each part ({text, pauseMs}, see plan.sentences) on its own with `voice` (default: the settings' voice) and
 * writes them, each followed by its pause, to one WAV file at `wavPath`.
 */
export async function synthesize(parts, settings, wavPath, voice = settings.voice) {
    const tts = await model(settings);
    const pieces = [];
    let rate = 24000;
    for (const { text, pauseMs } of parts) {
        const audio = await tts.generate(text, { voice, speed: settings.speed });
        rate = audio.sampling_rate;
        pieces.push(trimmed(audio.audio, rate, settings.audio.trimThresholdDb ?? -50));
        if (pauseMs > 0) pieces.push(new Float32Array(Math.round((rate * pauseMs) / 1000)));
    }
    const joined = new Float32Array(pieces.reduce((n, p) => n + p.length, 0));
    let at = 0;
    for (const p of pieces) {
        joined.set(p, at);
        at += p.length;
    }
    writeWav(wavPath, joined, rate);
}
