// The only file that knows the voice model. Another model (one that clones a voice, say) would be a second provider
// with the same synthesize(text, settings, wavPath) and a "provider" field in voice.json to pick it.
import { KokoroTTS } from 'kokoro-js';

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

/** Speaks `text` with `voice` (default: the settings' voice) and writes a WAV file to `wavPath`. */
export async function synthesize(text, settings, wavPath, voice = settings.voice) {
    const tts = await model(settings);
    const audio = await tts.generate(text, { voice, speed: settings.speed });
    await audio.save(wavPath);
}
