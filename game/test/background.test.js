import assert from 'node:assert/strict';
import {test} from 'node:test';
import EventEmitter from 'eventemitter3';
import {keepRunning} from '../src/core/background.js';

const fakeGame = () => {
    const calls = [];
    const loop = {
        smoothStep: true,
        sleep: () => calls.push('sleep'),
        wake: seamless => calls.push(`wake:${seamless}`),
        step: time => calls.push(`step:${time}`),
    };
    return {calls, game: {events: new EventEmitter(), loop, sound: {pauseOnBlur: true}}};
};
const fakeTimers = () => {
    const timers = new Map();
    let next = 1;
    return {
        timers,
        setTimer: (fn, ms) => { timers.set(next, fn); return next++; },
        clearTimer: id => timers.delete(id),
        tick: () => timers.forEach(fn => fn()),
    };
};

test('the audio keeps playing on blur, and attaching twice shares one hook', () => {
    const {game} = fakeGame();
    const timers = fakeTimers();
    const release = keepRunning(game, {...timers, isHidden: () => false});
    assert.equal(game.sound.pauseOnBlur, false);
    assert.equal(keepRunning(game, {...timers, isHidden: () => false}), release);
    game.events.emit('hidden');
    assert.equal(timers.timers.size, 1);
    release();
});

test('hidden steps the game with real time; visible brings the normal loop back', () => {
    const {game, calls} = fakeGame();
    const timers = fakeTimers();
    let clock = 1000;
    const release = keepRunning(game, {...timers, now: () => clock, isHidden: () => false});

    game.events.emit('hidden');
    assert.equal(game.loop.smoothStep, false);
    clock = 2000;
    timers.tick();
    clock = 3000;
    timers.tick();
    assert.deepEqual(calls, ['sleep', 'step:2000', 'step:3000']);

    game.events.emit('visible');
    assert.equal(timers.timers.size, 0);
    assert.equal(game.loop.smoothStep, true);
    assert.deepEqual(calls.slice(-1), ['wake:true']);
    release();
});

test('release puts everything back, hidden or not, and stops the timer', () => {
    for (const hiddenAtRelease of [false, true]) {
        const {game, calls} = fakeGame();
        const timers = fakeTimers();
        const release = keepRunning(game, {...timers, isHidden: () => false});
        if (hiddenAtRelease) game.events.emit('hidden');
        release();
        assert.equal(game.sound.pauseOnBlur, true);
        assert.equal(game.loop.smoothStep, true);
        assert.equal(timers.timers.size, 0);
        assert.equal(game.events.listenerCount('hidden'), 0);
        if (hiddenAtRelease) assert.equal(calls.at(-1), 'wake:true');
        // After release, nothing reacts any more, and a second release does nothing.
        game.events.emit('hidden');
        assert.equal(timers.timers.size, 0);
        assert.doesNotThrow(release);
    }
});

test('attached while already hidden, it starts stepping at once', () => {
    const {game} = fakeGame();
    const timers = fakeTimers();
    const release = keepRunning(game, {...timers, isHidden: () => true});
    assert.equal(timers.timers.size, 1);
    release();
});
