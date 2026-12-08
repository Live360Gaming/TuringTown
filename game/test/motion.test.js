import assert from 'node:assert/strict';
import {test} from 'node:test';
import {countUpValue, ENTRANCE_MS, sequenceLength, staggerDelays} from '../src/core/ui/motionMath.js';

test('a short group comes in one step apart', () => {
    assert.deepEqual(staggerDelays(4, {start: 100, step: 80, duration: 260}), [100, 180, 260, 340]);
});

test('a crowded group is squeezed so its last item still ends within the entrance budget', () => {
    const duration = 260;
    const delays = staggerDelays(30, {step: 80, duration});
    assert.equal(delays.length, 30);
    assert.ok(delays.at(-1) + duration <= ENTRANCE_MS, `${delays.at(-1) + duration}`);
    assert.ok(delays.every((d, i) => i === 0 || d >= delays[i - 1]), 'never out of order');
});

test('no items, no delays; one item starts at once', () => {
    assert.deepEqual(staggerDelays(0), []);
    assert.deepEqual(staggerDelays(1, {start: 50}), [50]);
});

test('a count up shows whole numbers, starts at from and ends exactly at to', () => {
    assert.equal(countUpValue(0, 1000, 0), 0);
    assert.equal(countUpValue(0, 1000, 1), 1000);
    assert.equal(countUpValue(0, 1000, 1.5), 1000);
    const middle = countUpValue(0, 1000, 0.5);
    assert.ok(Number.isInteger(middle) && middle > 500 && middle < 1000, `${middle}`);
    assert.equal(countUpValue(300, 100, 1), 100);
    assert.ok(countUpValue(300, 100, 0.5) < 300);
});

test('a sequence lasts until its last step ends', () => {
    assert.equal(sequenceLength([]), 0);
    assert.equal(sequenceLength([{delay: 0, duration: 400}, {delay: 900, duration: 300}, {delay: 1000, duration: 100}]), 1200);
});
