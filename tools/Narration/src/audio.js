// Turns the model's WAV into the clip the game plays: silence trimmed at both ends, a short lead-in and tail, the same
// loudness for every line (two-pass loudnorm), mono MP3 without tags. A `tempo` other than 1 makes the line faster
// (above 1) or slower (below 1) without changing its pitch.
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import ffmpegPath from 'ffmpeg-static';

const run = promisify(execFile);

function shape(a, tempo) {
    const trim = `silenceremove=start_periods=1:start_threshold=${a.trimThresholdDb}dB`;
    const stretch = tempo && tempo !== 1 ? [`atempo=${tempo}`] : [];
    return [trim, 'areverse', trim, 'areverse', ...stretch, `adelay=${a.leadInMs}:all=1`, `apad=pad_dur=${a.tailMs / 1000}`].join(',');
}

function loudnorm(a) {
    return `loudnorm=I=${a.loudnessLufs}:TP=${a.truePeakDb}:LRA=${a.loudnessRange}`;
}

async function ffmpeg(args) {
    const { stderr } = await run(ffmpegPath, ['-hide_banner', '-nostdin', '-y', ...args], { maxBuffer: 16 * 1024 * 1024 });
    return stderr;
}

/** Writes the finished MP3 for `wavPath` to `mp3Path`, at `tempo` (1: as the model spoke it). */
export async function finish(wavPath, mp3Path, a, tempo = 1) {
    if (!(tempo >= 0.5 && tempo <= 2)) throw new Error(`tempo ${tempo} is out of range: use 0.5 to 2`);
    const measured = await ffmpeg(['-i', wavPath, '-af', `${shape(a, tempo)},${loudnorm(a)}:print_format=json`, '-f', 'null', '-']);
    const json = measured.slice(measured.lastIndexOf('{'), measured.lastIndexOf('}') + 1);
    const m = JSON.parse(json);
    const second = `${loudnorm(a)}:measured_I=${m.input_i}:measured_TP=${m.input_tp}:measured_LRA=${m.input_lra}` +
        `:measured_thresh=${m.input_thresh}:offset=${m.target_offset}:linear=true`;
    await ffmpeg([
        '-i', wavPath, '-af', `${shape(a, tempo)},${second}`,
        '-ar', String(a.sampleRate), '-ac', '1',
        '-c:a', 'libmp3lame', '-q:a', String(a.mp3Quality),
        '-map_metadata', '-1', '-id3v2_version', '0', '-write_id3v1', '0',
        mp3Path,
    ]);
}

/**
 * A recording (any format ffmpeg reads) made into a Chatterbox reference clip: mono 24 kHz WAV, silence trimmed at both
 * ends, even loudness, at most 20 s.
 */
export async function importRef(inputPath, wavPath, a) {
    const trim = `silenceremove=start_periods=1:start_threshold=${a.trimThresholdDb}dB`;
    await ffmpeg([
        '-i', inputPath, '-af', [trim, 'areverse', trim, 'areverse', loudnorm(a)].join(','),
        '-t', '20', '-ac', '1', '-ar', '24000', '-c:a', 'pcm_s16le', '-map_metadata', '-1', wavPath,
    ]);
}
