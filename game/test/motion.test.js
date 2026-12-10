import assert from 'node:assert/strict';
import {test} from 'node:test';
import {countUpValue, ENTRANCE_MS, sequenceLength, staggerDelays} from '../src/core/ui/motionMath.js';
import {animate, fadeIn, popIn} from '../src/core/ui/motion.js';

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

// ---------------------------------------------------------------- motion.js on a stand-in scene (no Phaser needed)

/** A scene whose tweens are recorded, not run. status 5 is Phaser's RUNNING; more means paused, asleep or shut down. */
function fakeScene(status = 5) {
    const tweens = [];
    tweens.add = config => {
        const tween = {config, removed: false, remove() { this.removed = true; }, isDestroyed: () => false};
        tweens.push(tween);
        return tween;
    };
    return {tweens, sys: {settings: {status}}};
}

function fakeTarget({scale = 1, alpha = 1} = {}) {
    return {
        scaleX: scale, scaleY: scale, alpha, active: true,
        setScale(x, y = x) { this.scaleX = x; this.scaleY = y; return this; },
        setAlpha(a) { this.alpha = a; return this; },
    };
}

test('a scene nobody sees moving gets the end state and no tween', () => {
    const scene = fakeScene(6);
    const target = fakeTarget({scale: 2, alpha: 0.5});
    popIn(scene, target);
    fadeIn(scene, target);
    assert.equal(scene.tweens.length, 0);
    assert.deepEqual([target.scaleX, target.alpha], [2, 0.5]);
});

test('a running scene tweens from small and clear, tagged for the audit, and a snap lands on the end state', () => {
    const scene = fakeScene();
    const target = fakeTarget({scale: 2, alpha: 0.5});
    const handle = popIn(scene, target, {from: 0.5});
    assert.equal(scene.tweens.length, 1);
    assert.equal(scene.tweens[0].ttMotion, true);
    assert.deepEqual([target.scaleX, target.alpha], [1, 0]);

    handle.snap();
    assert.equal(scene.tweens[0].removed, true);
    assert.deepEqual([target.scaleX, target.alpha], [2, 0.5]);
});

test('a new animation of the same object first snaps the one still running', () => {
    const scene = fakeScene();
    const target = fakeTarget();
    popIn(scene, target);
    popIn(scene, target);
    assert.equal(scene.tweens[0].removed, true);
    assert.equal(scene.tweens.length, 2);
});

test('the end state is written when the tween completes, before its own onComplete', () => {
    const scene = fakeScene();
    const order = [];
    animate(scene, {targets: {}, onComplete: () => order.push('cosmetic')}, {final: () => order.push('final')});
    scene.tweens[0].config.onComplete();
    assert.deepEqual(order, ['final', 'cosmetic']);
});
