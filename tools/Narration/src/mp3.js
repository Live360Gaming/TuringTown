// Measures an MP3's length by walking its frames. TuringTown.Tests/Night/NarrationTests.cs does the same in C#, so the
// durationMs the tool writes is the one CI checks.

const BITRATES_V1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
const BITRATES_V2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
const SAMPLE_RATES = [44100, 48000, 32000];

/** Duration in milliseconds of an MPEG audio Layer III file (`Uint8Array`/`Buffer`). Throws if it has no frames. */
export function mp3DurationMs(data) {
    let pos = 0;
    if (data[0] === 0x49 && data[1] === 0x44 && data[2] === 0x33) { // ID3v2 tag
        const size = (data[6] << 21) | (data[7] << 14) | (data[8] << 7) | data[9];
        pos = 10 + size + ((data[5] & 0x10) ? 10 : 0);
    }
    let samples = 0;
    let sampleRate = 0;
    let first = true;
    while (pos + 4 <= data.length) {
        const b1 = data[pos + 1], b2 = data[pos + 2];
        if (data[pos] !== 0xFF || (b1 & 0xE0) !== 0xE0) break; // not a frame header: the end, or an ID3v1 tag
        const version = (b1 >> 3) & 3; // 3 = MPEG 1, 2 = MPEG 2, 0 = MPEG 2.5
        const layer = (b1 >> 1) & 3; // 1 = Layer III
        const bitrateIndex = b2 >> 4;
        const rateIndex = (b2 >> 2) & 3;
        if (version === 1 || layer !== 1 || bitrateIndex === 0 || bitrateIndex === 15 || rateIndex === 3) break;
        const mpeg1 = version === 3;
        const rate = SAMPLE_RATES[rateIndex] / (mpeg1 ? 1 : version === 2 ? 2 : 4);
        const bitrate = (mpeg1 ? BITRATES_V1 : BITRATES_V2)[bitrateIndex] * 1000;
        const length = Math.floor(((mpeg1 ? 144 : 72) * bitrate) / rate) + ((b2 >> 1) & 1);
        // The first frame may be a Xing/Info frame: it carries no audio, so decoders skip it.
        const tag = first ? Buffer.from(data.subarray(pos, Math.min(pos + 64, data.length))).toString('latin1') : '';
        if (!(tag.includes('Xing') || tag.includes('Info'))) samples += mpeg1 ? 1152 : 576;
        sampleRate = rate;
        first = false;
        pos += length;
    }
    if (!sampleRate) throw new Error('No MP3 frames found');
    return Math.round((samples / sampleRate) * 1000);
}
