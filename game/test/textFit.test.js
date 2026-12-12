import assert from 'node:assert/strict';
import {test} from 'node:test';
import {cutToFit, fitOneLine, setTextBox, shrinkToFit} from '../src/core/ui/textFit.js';

// A stand-in text: every character is half the font size wide, and every change counts as a redraw.
const fakeText = (text = '', size = 20) => ({
    text, size, redraws: 0,
    get width() { return this.text.length * this.size * 0.5; },
    setText(value) { this.text = value; this.redraws++; return this; },
    setFontSize(value) { this.size = value; this.redraws++; return this; },
});

test('a text that fits keeps its size', () => {
    const t = fakeText('hello');
    assert.equal(shrinkToFit(t, 100, 20, 10), true);
    assert.equal(t.size, 20);
});

test('a text too wide shrinks to the largest size that fits', () => {
    const t = fakeText('0123456789'); // 10 chars: width = 5 * size
    assert.equal(shrinkToFit(t, 80, 24, 10), true);
    assert.equal(t.size, 16);
});

test('the size steps stay on the step', () => {
    const t = fakeText('0123456789');
    assert.equal(shrinkToFit(t, 150, 44, 26, 2), true);
    assert.equal(t.size, 30);
    assert.equal(t.size % 2, 0);
});

test('no smaller than the floor', () => {
    const t = fakeText('0123456789');
    assert.equal(shrinkToFit(t, 20, 24, 12), false);
    assert.equal(t.size, 12);
});

test('cutting keeps the longest start that fits, with an ellipsis', () => {
    const t = fakeText('', 10); // 5 px a character
    cutToFit(t, 'abcdefghijklmnop', 40); // 8 characters fit: 7 and the ellipsis
    assert.equal(t.text, 'abcdefg…');
    assert.ok(t.width <= 40);
});

test('fitOneLine shrinks first, cuts only when it must, and measures a long text a few times only', () => {
    const t = fakeText('', 20);
    fitOneLine(t, 'a fairly long name that will never fit', 60, 20, 12);
    assert.equal(t.size, 12);
    assert.ok(t.text.endsWith('…'));
    assert.ok(t.width <= 60);
    assert.ok(t.redraws < 20, `${t.redraws} redraws`);
});

test('setTextBox sets the size and the wrap only when they change', () => {
    const calls = [];
    const t = {
        style: {fontSize: '20px', wordWrapWidth: 100, wordWrapUseAdvanced: true},
        setFontSize(px) { calls.push(`size ${px}`); this.style.fontSize = px; return this; },
        setWordWrapWidth(w, advanced) { calls.push(`wrap ${w}`); this.style.wordWrapWidth = w; this.style.wordWrapUseAdvanced = advanced; return this; },
    };
    setTextBox(t, 20, 100);
    assert.deepEqual(calls, []);
    setTextBox(t, 18, 100);
    setTextBox(t, '18px', 120);
    assert.deepEqual(calls, ['size 18px', 'wrap 120']);
    t.style.wordWrapUseAdvanced = false;
    setTextBox(t, 18, 120);
    assert.deepEqual(calls.at(-1), 'wrap 120');
});
