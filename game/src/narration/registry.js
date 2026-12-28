// The narration: the night's own lines in ./manifest.json, and each game's in minigames/<id>/data/narration.json,
// found by folder. An entry has key, category, file (under public/audio), title, transcript and duration. The server
// embeds the same files (Services/Games/NarrationManifest.cs). The clips are generated from the transcripts by
// tools/Narration, which also fills in the durations.
import nightLines from './manifest.json';

const gameLines = Object.values(import.meta.glob('../minigames/*/data/narration.json', {eager: true, import: 'default'}));
const entries = [nightLines, ...gameLines].flat();

/**
 * A gag line has a `speaker`, one of the town cast below (tools/Narration gives each its own voice); the rest are the
 * announcer's.
 * @typedef {{key: string, category: 'introduction'|'ending'|'goodbye'|'lobby_join'|'lobby_wait'|'lobby_ready'|'night_start'|'game_end'|'scoreboard'|'nobody_buzzed'|'writing_hurry'|'bot_caught'|'bots_escaped'|'sweep'|'close_matchup'|'town_writing'|'town_lineup'|'witty_writing'|'matchup_vote'|'pick_categories'|'warming_up'|'buzz_right'|'buzz_wrong'|'highlights'|'cue', speaker?: string, file: string, title: string, transcript: string, durationMs: number}} NarrationEntry
 */

/** The town cast, as their names show on a caption. */
export const SPEAKERS = {
    announcer: 'Announcer',
    mayor: 'The Mayor',
    neighbor: 'Nosy Neighbor',
    computer: 'Town Computer',
};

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

/** The keys of one category, optionally only those under one audio folder (a game's, such as `witty-bits`). */
export const keysIn = (category, folder) => entries
    .filter(entry => entry.category === category && (!folder || entry.file.startsWith(`${folder}/`)))
    .map(entry => entry.key);

export const audioKey = key => `tt_vo_${narrationEntry(key).key}`;

/** Audio key -> file under public/audio, for the TV's loader (phones never load narration). */
export const NARRATION_FILES = Object.fromEntries(entries.map(entry => [`tt_vo_${entry.key}`, entry.file]));
