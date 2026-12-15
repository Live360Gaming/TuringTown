// Samples to WAV, shared by the providers: trim each spoken part, join the parts with their pauses, write 16-bit mono.
import { writeFileSync } from 'node:fs';

// Kept around each part when its own silence is trimmed, so soft first and last sounds are not cut.
const MARGIN_MS = 30;

/** The samples without the silence at both ends (below the threshold, in dBFS), keeping a short margin. */
export function trimmed(samples, rate, thresholdDb) {
    const floor = 10 ** (thresholdDb / 20);
    let start = 0;
    let end = samples.length;
    while (start < end && Math.abs(samples[start]) < floor) start++;
    while (end > start && Math.abs(samples[end - 1]) < floor) end--;
    const margin = Math.round((rate * MARGIN_MS) / 1000);
    return samples.subarray(Math.max(0, start - margin), Math.min(samples.length, end + margin));
}

/** Each spoken part ({samples, pauseMs}) trimmed and followed by its silence, as one array. */
export function joinParts(parts, rate, thresholdDb = -50) {
    const pieces = [];
    for (const { samples, pauseMs } of parts) {
        pieces.push(trimmed(samples, rate, thresholdDb));
        if (pauseMs > 0) pieces.push(new Float32Array(Math.round((rate * pauseMs) / 1000)));
    }
    const joined = new Float32Array(pieces.reduce((n, p) => n + p.length, 0));
    let at = 0;
    for (const p of pieces) {
        joined.set(p, at);
        at += p.length;
    }
    return joined;
}

export function writeWav(path, samples, rate) {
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
