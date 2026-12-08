import assert from 'node:assert/strict';
import {test} from 'node:test';
import {formatMs, shownSecond, urgency} from '../src/core/countdown.js';

test('the timer is calm above 30 s, soon down to 10 s, urgent after, and none without a deadline', () => {
    assert.equal(urgency(null), 'none');
    assert.equal(urgency(45000), 'calm');
    assert.equal(urgency(30001), 'calm');
    assert.equal(urgency(30000), 'soon');
    assert.equal(urgency(10001), 'soon');
    assert.equal(urgency(10000), 'urgent');
    assert.equal(urgency(0), 'urgent');
});

test('the tick follows the second the timer shows, so it changes colour exactly when the text does', () => {
    assert.equal(shownSecond(null), null);
    assert.equal(shownSecond(30000), 30);
    assert.equal(shownSecond(30001), 31);
    assert.equal(formatMs(30001), '0:31');
    assert.equal(urgency(30001), 'calm');
    assert.equal(shownSecond(9001), 10);
    assert.equal(formatMs(10000), '0:10');
    assert.equal(urgency(10000), 'urgent');
});
