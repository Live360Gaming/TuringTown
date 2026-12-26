// The narration lists, found the way game/src/narration/registry.js and the server (NarrationManifest.cs) find them:
// the night's own lines in game/src/narration/manifest.json, and each game's in minigames/<id>/data/narration.json.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

export const TOOL_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..');
export const REPO_ROOT = resolve(TOOL_ROOT, '..', '..');
export const AUDIO_ROOT = join(REPO_ROOT, 'game', 'public', 'audio');

/** The lists, night first, then games in folder order. `id` is 'night' or the game's folder name. */
export function lists(repoRoot = REPO_ROOT) {
    const found = [{ id: 'night', path: join(repoRoot, 'game', 'src', 'narration', 'manifest.json') }];
    const games = join(repoRoot, 'game', 'src', 'minigames');
    for (const game of readdirSync(games, { withFileTypes: true }).filter(d => d.isDirectory()).map(d => d.name).sort()) {
        const path = join(games, game, 'data', 'narration.json');
        if (existsSync(path)) found.push({ id: game, path });
    }
    return found;
}

/** Every line, with the list it came from. Throws on a key used twice, as the game and the server do. */
export function readLines(repoRoot = REPO_ROOT) {
    const lines = [];
    const seen = new Set();
    for (const { id, path } of lists(repoRoot)) {
        for (const entry of JSON.parse(readFileSync(path, 'utf8'))) {
            if (seen.has(entry.key)) throw new Error(`Two narration lines use the key "${entry.key}"`);
            seen.add(entry.key);
            lines.push({ listId: id, listPath: path, entry });
        }
    }
    return lines;
}
