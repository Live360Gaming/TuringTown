import assert from 'node:assert/strict';
import {test} from 'node:test';
import {existsSync, readdirSync, readFileSync, statSync} from 'node:fs';
import {dirname, join, relative} from 'node:path';
import {fileURLToPath} from 'node:url';

// A game on the client is its folder, minigames/<id>/: game.js (what core needs: id, music, hooks), index.js (its
// SCENES) and, for a game with actions, api.js. Core finds them by folder (minigames/games.js, main.js), so these
// checks read the source: Phaser and import.meta.glob do not load under node.

const here = dirname(fileURLToPath(import.meta.url));
const src = join(here, '..', 'src');
const minigames = join(src, 'minigames');

const pascal = id => id.split('-').map(part => part.charAt(0).toUpperCase() + part.slice(1)).join('');
const read = path => readFileSync(path, 'utf8');
const folders = readdirSync(minigames).filter(name => statSync(join(minigames, name)).isDirectory());

function filesUnder(dir) {
    return readdirSync(dir).flatMap(name => {
        const path = join(dir, name);
        return statSync(path).isDirectory() ? filesUnder(path) : [path];
    });
}

test('every game folder has a game.js with its own id and an index.js with its scenes', () => {
    assert.ok(folders.length >= 4);
    for (const folder of folders) {
        const game = join(minigames, folder, 'game.js');
        const index = join(minigames, folder, 'index.js');
        assert.ok(existsSync(game), `${folder}/game.js`);
        assert.ok(existsSync(index), `${folder}/index.js`);
        assert.match(read(game), new RegExp(`\\bid:\\s*'${folder}'`), `${folder}/game.js names its folder as its id`);
        assert.match(read(game), /\btrackFor\b/, `${folder}/game.js gives its music`);
        assert.match(read(index), /export const SCENES = \[/, `${folder}/index.js exports SCENES`);
    }
});

test('a game data/game.json has the same id as its folder', () => {
    for (const folder of folders) {
        const file = join(minigames, folder, 'data', 'game.json');
        if (existsSync(file)) assert.equal(JSON.parse(read(file)).id, folder);
    }
});

test('every scene of a game is keyed with its game id, and its index.js lists it', () => {
    for (const folder of folders) {
        const index = read(join(minigames, folder, 'index.js'));
        for (const file of filesUnder(join(minigames, folder, 'scenes')).filter(f => f.endsWith('.js'))) {
            for (const match of read(file).matchAll(/export class (\w+)[^{]*\{[\s\S]*?super\(\s*'(\w+)'/g)) {
                const [, name, key] = match;
                assert.ok(key.startsWith(pascal(folder)), `${relative(src, file)}: ${key} starts with ${pascal(folder)}`);
                assert.match(index, new RegExp(`\\b${name}\\b`), `${folder}/index.js lists ${name}`);
            }
        }
    }
});

test('game scenes are registered before the overlays, so the overlays draw on top', () => {
    const main = read(join(src, 'main.js'));
    const scenes = main.slice(main.indexOf('scene: ['));
    assert.ok(scenes.indexOf('...GAME_SCENES') > 0);
    assert.ok(scenes.indexOf('...GAME_SCENES') < scenes.indexOf('HostSettings'));
    assert.ok(scenes.indexOf('...GAME_SCENES') < scenes.indexOf('PresenceToast'));
});

test('the client calls only the shared hub methods; game actions go through Act', () => {
    const shared = new Set(['JoinAsHost', 'JoinAsPlayer', 'LeaveRoom', 'CloseRoom', 'SetReady', 'ChangeCharacter', 'StartGame',
        'ContinueNight', 'SetPaused', 'TutorialStep', 'TutorialDone', 'Act']);
    const other = [];
    for (const file of filesUnder(src).filter(f => f.endsWith('.js'))) {
        for (const match of read(file).matchAll(/\binvoke\(\s*['"](\w+)['"]/g)) {
            if (!shared.has(match[1])) other.push(`${relative(src, file)} ${match[1]}`);
        }
    }
    assert.deepEqual(other, []);
});

test('narration keys are unique across the night list and every game list, and each game keeps its own lines', () => {
    const night = JSON.parse(read(join(src, 'narration', 'manifest.json')));
    const nightOnly = ['goodbye', 'lobby_join', 'lobby_wait', 'lobby_ready', 'night_start', 'scoreboard', 'highlights', 'warming_up'];
    assert.ok(night.every(entry => [...nightOnly, 'cue'].includes(entry.category)), 'the night list holds only the night\'s own lines (goodbyes, lobby, start, scoreboard, highlights and waiting gags, and its cues)');
    const keys = night.map(entry => entry.key);
    for (const folder of folders) {
        const file = join(minigames, folder, 'data', 'narration.json');
        if (!existsSync(file)) continue;
        const lines = JSON.parse(read(file));
        assert.ok(lines.every(entry => !nightOnly.includes(entry.category)), `${folder} has none of the night's own lines`);
        keys.push(...lines.map(entry => entry.key));
    }
    assert.deepEqual(keys.filter((key, i) => keys.indexOf(key) !== i), []);
});
