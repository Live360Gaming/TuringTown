// The Kokoro voice model (kokoro-js, on the CPU). The other provider, provider-chatterbox.js, has the same
// synthesize(parts, settings, wavPath) and voices(settings); a line's "provider" in voice.json picks one.
import { KokoroTTS } from 'kokoro-js';
import { joinParts, writeWav } from './wav.js';

let loading = null;
let loadedFor = '';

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

/**
 * Speaks each part ({text, pauseMs}, see plan.sentences) on its own with `voice` (default: the settings' voice) and
 * writes them, each followed by its pause, to one WAV file at `wavPath`.
 */
export async function synthesize(parts, settings, wavPath, voice = settings.voice) {
    const tts = await model(settings);
    const spoken = [];
    let rate = 24000;
    for (const { text, pauseMs } of parts) {
        const audio = await tts.generate(text, { voice, speed: settings.speed });
        rate = audio.sampling_rate;
        spoken.push({ samples: audio.audio, pauseMs });
    }
    writeWav(wavPath, joinParts(spoken, rate, settings.audio.trimThresholdDb ?? -50), rate);
}
