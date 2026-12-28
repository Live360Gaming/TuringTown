// What the model is asked to say, and which lines need generating. Pure, so it is unit tested without the model.
import { createHash } from 'node:crypto';

const escape = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/**
 * The text the model speaks: the transcript with the pronounce table applied (whole word -> a respelling the model says
 * right, e.g. "BUZZ" -> "buzz"). kokoro-js has no phoneme markup: brackets and slashes would be read out. The transcript
 * itself stays untouched, since it is the caption players read.
 */
export function spokenText(transcript, pronounce = {}) {
    let text = transcript;
    for (const [word, respelling] of Object.entries(pronounce)) {
        if (/[[\]/()]/.test(respelling)) throw new Error(`pronounce "${word}": use a plain respelling, not markup`);
        text = text.replace(new RegExp(`(?<!\\w)${escape(word)}(?!\\w)`, 'g'), respelling);
    }
    return text;
}

/**
 * The spoken text cut into sentences, each with the silence to put after it. Kokoro runs one sentence into the next
 * with hardly a breath, so each is spoken on its own and joined with `pauses.sentenceMs` (`pauses.emphaticMs` after a
 * question or an exclamation; none after the last). A sentence ends at . ! ? or ... followed by a space.
 */
export function sentences(text, pauses = {}) {
    const { sentenceMs = 0, emphaticMs = sentenceMs } = pauses;
    const parts = text.trim().split(/(?<=[.!?…])\s+/).map(s => s.trim()).filter(Boolean);
    return parts.map((s, i) => ({
        text: s,
        pauseMs: i === parts.length - 1 ? 0 : /[!?]["')\]]?$/.test(s) ? emphaticMs : sentenceMs,
    }));
}

/**
 * The settings for one line: voice.json's shared settings, then its list's block (`lists.<id>`), then, for a line with
 * a `speaker`, that character's block in `cast` (the gags are said by a cast of town characters, each its own voice).
 * `pronounce`, `audio` and `pauses` merge key by key, so a block can add a word or change one number.
 */
export function settingsFor(config, listId, speaker) {
    const { lists = {}, cast = {}, ...shared } = config;
    if (speaker && !cast[speaker]) throw new Error(`Unknown speaker "${speaker}": add it to "cast" in voice.json`);
    const layers = [shared, lists[listId] ?? {}, speaker ? cast[speaker] : {}];
    const merged = key => Object.assign({}, ...layers.map(layer => layer[key]));
    return {
        ...Object.assign({}, ...layers),
        pronounce: merged('pronounce'),
        audio: merged('audio'),
        pauses: merged('pauses'),
    };
}

/**
 * The keys a narration entry may set for itself, over its list's and speaker's settings: the voice model (`provider`), more or less feeling
 * (`exaggeration`), Chatterbox's pacing (`cfgWeight`, lower is slower), the finished line's `tempo`, and the `seed` of
 * the take picked for it (`npm run pick`).
 */
export const LINE_SETTINGS = ['provider', 'exaggeration', 'cfgWeight', 'tempo', 'seed'];

/** A line's settings: `base` (from settingsFor) with what the entry sets for itself. */
export function lineSettings(base, entry) {
    const own = Object.fromEntries(LINE_SETTINGS.filter(k => entry[k] !== undefined).map(k => [k, entry[k]]));
    return { ...base, ...own };
}

/**
 * A hash of everything that changes how a line sounds: its spoken text and the shared settings. A Chatterbox line
 * adds its emotion settings and its reference clip (`refHash`, filled in by the caller); a Kokoro line hashes as it
 * always has, so adding the other provider marks no Kokoro line for regeneration. A `tempo` other than 1 is hashed
 * for every provider.
 */
export function lineHash(transcript, settings) {
    const { model, dtype, voice, speed, audio, pronounce, pauses } = settings;
    const fields = { text: spokenText(transcript, pronounce), model, dtype, voice, speed, audio, pauses };
    if (settings.provider && settings.provider !== 'kokoro') {
        const { provider, exaggeration, cfgWeight, temperature, seed, refHash } = settings;
        Object.assign(fields, { provider, exaggeration, cfgWeight, temperature, seed, refHash });
    }
    if (settings.tempo !== undefined && settings.tempo !== 1) fields.tempo = settings.tempo;
    return createHash('sha256').update(JSON.stringify(fields)).digest('hex').slice(0, 16);
}

/** 'current', 'new' (never generated), 'transcript' (changed since) or 'settings' (voice settings changed since). */
export function lineStatus(entry, generated, settings) {
    const record = generated[entry.key];
    if (!record) return 'new';
    if (record.transcript !== entry.transcript) return 'transcript';
    if (record.hash !== lineHash(entry.transcript, settings)) return 'settings';
    return 'current';
}
