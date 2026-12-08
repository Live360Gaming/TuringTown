import assert from 'node:assert/strict';
import {test} from 'node:test';
import EventEmitter from 'eventemitter3';
import {GameDirector} from '../src/core/director.js';

// The director only needs Phaser's scene manager (start, stop, getScene) and the session's state events.
function fakeGame(keys) {
    const calls = [];
    const starts = [];
    return {
        calls,
        starts,
        scene: {
            getScene: key => (keys.includes(key) ? {key} : null),
            start: (key, data) => {
                calls.push(`start ${key}`);
                starts.push(data);
            },
            stop: key => calls.push(`stop ${key}`),
        },
    };
}

function fakeSession(role, state = null) {
    const session = new EventEmitter();
    session.role = role;
    session.state = state;
    return session;
}

// The out-of-date banner is a DOM element; a stand-in document records it.
function withDocument(run) {
    const added = [];
    const previous = globalThis.document;
    globalThis.document = {
        getElementById: id => added.find(el => el.id === id) ?? null,
        createElement: () => ({style: {}, setAttribute() {}}),
        body: {append: el => added.push(el)},
    };
    try {
        return run(added);
    } finally {
        globalThis.document = previous;
    }
}

const state = (gameId, stage, extra = {}) => ({gameId, stage, round: 0, step: 0, ...extra});

test('a stage is shown by the scene named <GameId><Role><Stage>, and the lobby by the lobby key', () => {
    const game = fakeGame(['Host', 'TuringTownHostDiscussion', 'GameNightHostScoreboard']);
    const session = fakeSession('host');
    const director = new GameDirector(game, session, 'Host');
    director.start();

    session.emit('state', state('turing-town', 'Discussion'));
    session.emit('state', state('game-night', 'Scoreboard'));
    session.emit('state', state('game-night', 'Lobby'));

    assert.deepEqual(game.calls, [
        'stop Host', 'start TuringTownHostDiscussion',
        'stop TuringTownHostDiscussion', 'start GameNightHostScoreboard',
        'stop GameNightHostScoreboard', 'start Host',
    ]);
});

test('a new state for the screen already showing does not restart it', () => {
    const game = fakeGame(['PlayerLobby', 'ShoutOutPlayerQuestion']);
    const session = fakeSession('player');
    new GameDirector(game, session, 'PlayerLobby').start();

    session.emit('state', state('shout-out', 'Question', {round: 1}));
    session.emit('state', state('shout-out', 'Question', {round: 1, pausedAtUtcMs: 5}));
    session.emit('state', state('shout-out', 'Question', {round: 2}));

    assert.deepEqual(game.calls, ['stop PlayerLobby', 'start ShoutOutPlayerQuestion']);
});

test('a phone that rejoins mid-game opens straight onto the current stage', () => {
    const game = fakeGame(['PlayerLobby', 'WittyBitsPlayerWriting']);
    const session = fakeSession('player', state('witty-bits', 'Writing'));
    const director = new GameDirector(game, session, 'PlayerLobby');

    director.start();

    assert.deepEqual(game.calls, ['stop PlayerLobby', 'start WittyBitsPlayerWriting']);
    assert.equal(director.current, 'WittyBitsPlayerWriting');
});

test('a stage this page has no scene for keeps the current screen and asks for a reload once', () => {
    withDocument(added => {
        const game = fakeGame(['Host']);
        const session = fakeSession('host');
        const director = new GameDirector(game, session, 'Host');
        const warn = console.warn;
        console.warn = () => {};
        try {
            director.start();
            session.emit('state', state('some-new-game', 'Guess'));
            session.emit('state', state('some-new-game', 'Spread'));
        } finally {
            console.warn = warn;
        }

        assert.deepEqual(game.calls, []);
        assert.equal(director.current, 'Host');
        assert.equal(added.length, 1);
        assert.equal(added[0].id, 'tt-out-of-date');
    });
});

test('after stop the director no longer follows the session', () => {
    const game = fakeGame(['Host', 'TuringTownHostVoting']);
    const session = fakeSession('host');
    const director = new GameDirector(game, session, 'Host');
    director.start();
    director.stop();

    session.emit('state', state('turing-town', 'Voting'));

    assert.deepEqual(game.calls, []);
});

test('every scene starts with fresh data, so a scene never sees the data of an earlier visit', () => {
    const game = fakeGame(['PlayerLobby', 'TuringTownPlayerVoting']);
    const session = fakeSession('player');
    new GameDirector(game, session, 'PlayerLobby').start();

    session.emit('state', state('turing-town', 'Voting'));
    session.emit('state', state('game-night', 'Lobby'));

    assert.deepEqual(game.calls, ['stop PlayerLobby', 'start TuringTownPlayerVoting', 'stop TuringTownPlayerVoting', 'start PlayerLobby']);
    assert.deepEqual(game.starts, [{}, {}]);
});
