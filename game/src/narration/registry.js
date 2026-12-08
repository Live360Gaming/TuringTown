// The recorded narration: the night's own lines in ./manifest.json, and each game's in minigames/<id>/data/narration.json,
// found by folder. An entry has key, category, file (under public/audio), title, transcript and duration. The server
// embeds the same files (Services/Games/NarrationManifest.cs). The transcripts are the script the lines were recorded
// from; they have not been checked against the audio.
import nightLines from './manifest.json';

const gameLines = Object.values(import.meta.glob('../minigames/*/data/narration.json', {eager: true, import: 'default'}));
const entries = [nightLines, ...gameLines].flat();

/** @typedef {{key: string, category: 'introduction'|'transition'|'ending'|'goodbye', file: string, title: string, transcript: string, durationMs: number}} NarrationEntry */

const BY_KEY = new Map();
for (const entry of entries) {
    if (BY_KEY.has(entry.key)) throw new Error(`Two narration lines use the key "${entry.key}"`);
    BY_KEY.set(entry.key, entry);
}

/** The entry for `key`. Throws on a key that does not exist, so a typo fails loudly. @returns {NarrationEntry} */
export function narrationEntry(key) {
    const entry = BY_KEY.get(key);
    if (!entry) throw new Error(`Unknown narration key "${key}"`);
    return entry;
}

export const audioKey = key => `tt_vo_${narrationEntry(key).key}`;

/** Audio key -> file under public/audio, for the TV's loader (phones never load narration). */
export const NARRATION_FILES = Object.fromEntries(entries.map(entry => [`tt_vo_${entry.key}`, entry.file]));
