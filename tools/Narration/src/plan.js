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
 * The settings for one list: voice.json's shared settings with that list's block (`lists.<id>`) laid over them.
 * `pronounce` and `audio` merge key by key, so a list can add a word or change one number.
 */
export function settingsFor(config, listId) {
    const { lists = {}, ...shared } = config;
    const own = lists[listId] ?? {};
    return {
        ...shared,
        ...own,
        pronounce: { ...shared.pronounce, ...own.pronounce },
        audio: { ...shared.audio, ...own.audio },
    };
}

/** A hash of everything that changes how a line sounds: its spoken text and the shared settings. */
export function lineHash(transcript, settings) {
    const { model, dtype, voice, speed, audio, pronounce } = settings;
    const payload = JSON.stringify({ text: spokenText(transcript, pronounce), model, dtype, voice, speed, audio });
    return createHash('sha256').update(payload).digest('hex').slice(0, 16);
}

/** 'current', 'new' (never generated), 'transcript' (changed since) or 'settings' (voice settings changed since). */
export function lineStatus(entry, generated, settings) {
    const record = generated[entry.key];
    if (!record) return 'new';
    if (record.transcript !== entry.transcript) return 'transcript';
    if (record.hash !== lineHash(entry.transcript, settings)) return 'settings';
    return 'current';
}
