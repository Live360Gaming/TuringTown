import assert from 'node:assert/strict';
import {test} from 'node:test';
import {readdirSync, readFileSync, statSync} from 'node:fs';
import {dirname, join} from 'node:path';
import {fileURLToPath} from 'node:url';

// Every stage the server sends (pinned in TuringTown.Tests/Baselines/stages.txt) must have a TV scene and a phone scene,
// keyed `<GameId><Role><Stage>` (see core/director.js), or that screen would show the "out of date" banner instead.
// Scenes are found in the source, since Phaser cannot load under node.

const here = dirname(fileURLToPath(import.meta.url));
const src = join(here, '..', 'src');
const stagesFile = join(here, '..', '..', 'TuringTown.Tests', 'Baselines', 'stages.txt');

const pascal = id => id.split('-').map(part => part.charAt(0).toUpperCase() + part.slice(1)).join('');

function filesUnder(dir) {
    return readdirSync(dir).flatMap(name => {
        const path = join(dir, name);
        return statSync(path).isDirectory() ? filesUnder(path) : path.endsWith('.js') ? [path] : [];
    });
}

/** Every scene key a scene passes to its base class: super('Key'), super("Key") or super('Key', ...). */
function sceneKeys() {
    const keys = [];
    for (const file of filesUnder(src)) {
        for (const match of readFileSync(file, 'utf8').matchAll(/super\(\s*(['"])(\w+)\1/g)) keys.push(match[2]);
    }
    return keys;
}

/** [gameId, stage] for every stage the server sends, apart from the lobby (its scene is Host / PlayerLobby). */
function serverStages() {
    return readFileSync(stagesFile, 'utf8').split('\n')
        .map(line => line.trim()).filter(line => line && !line.startsWith('#'))
        .map(line => line.split(' ').slice(0, 2))
        .filter(([, stage]) => stage !== 'Lobby');
}

test('every stage the server sends has a TV scene and a phone scene', () => {
    const keys = new Set(sceneKeys());
    const missing = [];
    for (const [gameId, stage] of serverStages()) {
        for (const role of ['Host', 'Player']) {
            const key = `${pascal(gameId)}${role}${stage}`;
            if (!keys.has(key)) missing.push(key);
        }
    }
    assert.deepEqual(missing, []);
});

test('no two scenes share a key', () => {
    const keys = sceneKeys();
    const twice = keys.filter((key, i) => keys.indexOf(key) !== i);
    assert.deepEqual(twice, []);
});
