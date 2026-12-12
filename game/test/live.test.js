import assert from 'node:assert/strict';
import {test} from 'node:test';
import {LiveSpeech} from '../src/core/narration/live.js';

/** Live speech with fake clips, music and timers. `tick()` runs the timers that are due; `end(id)` finishes a clip. */
function setup({lead = 0, blocked = false} = {}) {
    const log = {created: [], played: [], stopped: [], duck: false, ducks: []};
    const timers = [];
    const ends = new Map();
    const speech = new LiveSpeech({
        create: (id, volume) => {
            log.created.push({id, volume});
            return {
                play: () => {
                    log.played.push(id);
                    return blocked ? Promise.reject(new Error('blocked')) : Promise.resolve();
                },
                onEnd: callback => ends.set(id, callback),
                stop: () => log.stopped.push(id),
            };
        },
        volume: () => 0.5,
        duck: on => {
            log.duck = on;
            log.ducks.push(on);
        },
        duckLead: () => lead,
        setTimeout: (callback, ms) => timers.push({callback, ms}),
    });
    const tick = async () => {
        for (const timer of timers.splice(0)) timer.callback();
        await Promise.resolve();
        await Promise.resolve();
    };
    return {speech, log, timers, tick, end: id => ends.get(id)()};
}

test('a clip plays once the music is down, and the music comes back when it ends', async () => {
    const {speech, log, timers, tick, end} = setup({lead: 400});

    speech.play('q1');
    assert.equal(log.duck, true);
    assert.deepEqual(log.played, [], 'it waits for the music to go down');
    assert.equal(timers[0].ms, 400);
    assert.deepEqual(log.created, [{id: 'q1', volume: 0.5}]);

    await tick();
    assert.deepEqual(log.played, ['q1']);
    end('q1');
    assert.equal(log.duck, false);
});

test('a redrawn screen bringing the same clip back does not say it again', async () => {
    const {speech, log, tick} = setup();

    speech.play('q1');
    await tick();
    const stop = speech.play('q1');
    await tick();

    assert.deepEqual(log.played, ['q1']);
    assert.deepEqual(log.created.map(c => c.id), ['q1']);
    stop();
    assert.deepEqual(log.stopped, [], 'the no-op stop of a repeat does not cut the first one off');
});

test('leaving the screen stops the clip and brings the music back; a later stop does nothing', async () => {
    const {speech, log, tick} = setup();

    const stop = speech.play('q1');
    await tick();
    stop();
    assert.deepEqual(log.stopped, ['q1']);
    assert.equal(log.duck, false);

    stop();
    assert.deepEqual(log.stopped, ['q1']);
});

test('leaving before the music is down means the clip never starts', async () => {
    const {speech, log, tick} = setup({lead: 400});

    const stop = speech.play('q1');
    stop();
    await tick();

    assert.deepEqual(log.played, []);
    assert.equal(log.duck, false);
});

test('the next question stops the one still talking, and the old stop cannot cut off the new one', async () => {
    const {speech, log, tick, end} = setup();

    const stopFirst = speech.play('q1');
    await tick();
    speech.play('q2');
    await tick();
    assert.deepEqual(log.stopped, ['q1']);
    assert.deepEqual(log.played, ['q1', 'q2']);
    assert.equal(log.duck, true);

    stopFirst();
    end('q1');
    assert.deepEqual(log.stopped, ['q1']);
    assert.equal(log.duck, true, 'the old clip ending late does not bring the music back under the new one');
    end('q2');
    assert.equal(log.duck, false);
});

test('a blocked or failed clip brings the music back (the words are on screen anyway)', async () => {
    const {speech, log, tick} = setup({blocked: true});

    speech.play('q1');
    await tick();

    assert.deepEqual(log.played, ['q1']);
    assert.equal(log.duck, false);
});

test('no clip id plays nothing', () => {
    const {speech, log} = setup();

    speech.play(null)();
    speech.play('')();

    assert.deepEqual(log.created, []);
    assert.deepEqual(log.ducks, []);
});
