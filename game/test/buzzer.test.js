import {test} from 'node:test';
import assert from 'node:assert/strict';
import {BUZZER, buzzerHint, buzzerState} from '../src/minigames/shout-out/buzzer.js';

const data = {buzzOpensAtUtcMs: 5000, freezeMs: 1000};

test('the buzzer waits, then opens', () => {
    assert.equal(buzzerState(data, 4999, false), BUZZER.WAIT);
    assert.equal(buzzerState(data, 5000, false), BUZZER.OPEN);
});

test('an early press is frozen until a moment after the opening, however early it was', () => {
    assert.equal(buzzerState(data, 100, true), BUZZER.FROZEN);
    assert.equal(buzzerState(data, 5999, true), BUZZER.FROZEN);
    assert.equal(buzzerState(data, 6000, true), BUZZER.OPEN);
});

test('a pause that moves the opening moves the end of the freeze', () => {
    assert.equal(buzzerState({...data, buzzOpensAtUtcMs: 9000}, 6000, true), BUZZER.FROZEN);
});

test('the hint says what to do now', () => {
    assert.match(buzzerHint(BUZZER.WAIT, {out: []}), /Wait for red/);
    assert.match(buzzerHint(BUZZER.WAIT, {out: ['x']}), /Your chance/);
    assert.match(buzzerHint(BUZZER.FROZEN), /frozen/);
    assert.equal(buzzerHint(BUZZER.OPEN, {double: true}), 'Double points. BUZZ!');
});
