// Turns the model's WAV into the clip the game plays: silence trimmed at both ends, a short lead-in and tail, the same
// loudness for every line (two-pass loudnorm), mono MP3 without tags.
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import ffmpegPath from 'ffmpeg-static';

const run = promisify(execFile);

function shape(a) {
    const trim = `silenceremove=start_periods=1:start_threshold=${a.trimThresholdDb}dB`;
    return [trim, 'areverse', trim, 'areverse', `adelay=${a.leadInMs}:all=1`, `apad=pad_dur=${a.tailMs / 1000}`].join(',');
}

function loudnorm(a) {
    return `loudnorm=I=${a.loudnessLufs}:TP=${a.truePeakDb}:LRA=${a.loudnessRange}`;
}

async function ffmpeg(args) {
    const { stderr } = await run(ffmpegPath, ['-hide_banner', '-nostdin', '-y', ...args], { maxBuffer: 16 * 1024 * 1024 });
    return stderr;
}

/** Writes the finished MP3 for `wavPath` to `mp3Path`. */
export async function finish(wavPath, mp3Path, a) {
    const measured = await ffmpeg(['-i', wavPath, '-af', `${shape(a)},${loudnorm(a)}:print_format=json`, '-f', 'null', '-']);
    const json = measured.slice(measured.lastIndexOf('{'), measured.lastIndexOf('}') + 1);
    const m = JSON.parse(json);
    const second = `${loudnorm(a)}:measured_I=${m.input_i}:measured_TP=${m.input_tp}:measured_LRA=${m.input_lra}` +
        `:measured_thresh=${m.input_thresh}:offset=${m.target_offset}:linear=true`;
    await ffmpeg([
        '-i', wavPath, '-af', `${shape(a)},${second}`,
        '-ar', String(a.sampleRate), '-ac', '1',
        '-c:a', 'libmp3lame', '-q:a', String(a.mp3Quality),
        '-map_metadata', '-1', '-id3v2_version', '0', '-write_id3v1', '0',
        mp3Path,
    ]);
}
