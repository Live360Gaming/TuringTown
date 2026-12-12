import assert from 'node:assert/strict';
import {test} from 'node:test';
import {pickerShape} from '../src/core/stage/playerMetrics.js';
import {jumpToEnd} from '../src/core/tutorial/animations.js';

test('the picker is one row when the faces fit, two balanced rows up to twice that, then a strip', () => {
    // 100 px wide at 25 px tiles: four columns.
    assert.deepEqual(pickerShape(4, 100, 25), {mode: 'grid', cols: 4, rows: 1});
    assert.deepEqual(pickerShape(7, 100, 25), {mode: 'grid', cols: 4, rows: 2});
    assert.deepEqual(pickerShape(5, 100, 25), {mode: 'grid', cols: 3, rows: 2});
    assert.deepEqual(pickerShape(9, 100, 25), {mode: 'strip', cols: 9, rows: 1});
});

test('a narrow picker still counts three columns', () => {
    assert.deepEqual(pickerShape(6, 40, 25), {mode: 'grid', cols: 3, rows: 2});
    assert.equal(pickerShape(7, 40, 25).mode, 'strip');
});

test('a tutorial move skipped under reduced motion puts its targets where it would have left them', () => {
    const a = {x: 0, alpha: 0, scale: 0.5};
    const b = {x: 0, alpha: 0, scale: 0.5};
    let completed = 0;
    jumpToEnd({targets: [a, b], x: 40, alpha: {from: 0, to: 1}, scale: 1, duration: 300, delay: 50, ease: 'Back.easeOut',
        onComplete: () => completed++});
    assert.deepEqual(a, {x: 40, alpha: 1, scale: 1});
    assert.deepEqual(b, {x: 40, alpha: 1, scale: 1});
    assert.equal(completed, 1);
});

test('a single target works too, and settings are not written onto it', () => {
    const t = {y: 10};
    jumpToEnd({targets: t, y: 90, duration: 100, hold: 20, repeat: 0});
    assert.deepEqual(t, {y: 90});
});
