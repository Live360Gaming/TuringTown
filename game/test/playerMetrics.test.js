import assert from 'node:assert/strict';
import {test} from 'node:test';
import {COMPACT_HEIGHT, MIN_BODY, MIN_TOUCH, gridColumns, measure, regions, stackPositions} from '../src/core/stage/playerMetrics.js';

// The nine player screens from the UI audit.
const SCREENS = {
    'iPhone SE': [375, 667],
    'iPhone 14': [390, 844],
    'Pixel 7': [412, 915],
    'small Android': [360, 640],
    'Galaxy Fold (folded)': [280, 653],
    'iPhone 14 landscape': [844, 390],
    'iPhone SE landscape': [667, 375],
    'iPad': [820, 1180],
    'laptop': [1366, 768],
};

test('a short screen is compact, a narrow tall one is a phone, anything bigger is a tablet', () => {
    assert.equal(measure({width: 844, height: 390}).cls, 'compact');
    assert.equal(measure({width: 390, height: 844}).cls, 'phone');
    assert.equal(measure({width: 820, height: 1180}).cls, 'tablet');
    assert.equal(measure({width: 1366, height: 768}).cls, 'tablet');
    // The keyboard taking half of a portrait phone makes it compact too.
    assert.equal(measure({width: 390, height: COMPACT_HEIGHT - 1}).cls, 'compact');
});

for (const [name, [width, height]] of Object.entries(SCREENS)) {
    test(`${name}: text and touch targets never drop under the floors, and the card fits the screen`, () => {
        const m = measure({width, height});
        assert.ok(m.type.body >= MIN_BODY, `body ${m.type.body}`);
        assert.ok(m.button.height >= MIN_TOUCH, `button ${m.button.height}`);
        assert.ok(m.headerH >= MIN_TOUCH, `header ${m.headerH}`);
        assert.ok(m.left >= 0 && m.right <= width, 'card inside the width');
        assert.ok(m.top >= 0 && m.bottom <= height, 'card inside the height');
        assert.ok(m.type.title >= m.type.heading && m.type.heading >= m.type.body, 'a clear type hierarchy');
    });
}

test('a phone on its side gets two columns; a portrait phone gets one', () => {
    assert.equal(measure({width: 844, height: 390}).columns, 2);
    assert.equal(measure({width: 390, height: 844}).columns, 1);
});

test('on a tablet or laptop the card stays a column instead of stretching edge to edge', () => {
    const m = measure({width: 1366, height: 768});
    assert.ok(m.panelW <= 640);
    assert.equal(m.cx, 683);
});

test('uneven safe-area insets keep the card centred in the visible part', () => {
    const m = measure({width: 844, height: 390, safe: {top: 0, right: 0, bottom: 21, left: 47}});
    assert.ok(m.left >= 47);
    assert.equal(m.cx, 47 + (844 - 47) / 2);
});

test('the footer is pinned to the bottom of the card and the content ends above it', () => {
    const m = measure({width: 390, height: 844});
    const {content, footer} = regions(m, 56);
    assert.equal(footer.y + footer.h, m.bottom - m.pad);
    assert.ok(content.y + content.h <= footer.y);
    assert.ok(content.y >= m.top + m.headerH);
});

test('a stack that fits is centred; one that does not starts at the top and scrolls', () => {
    const fits = stackPositions([40, 60], 10, {y: 100, h: 300});
    assert.equal(fits.total, 110);
    assert.equal(fits.overflow, false);
    assert.deepEqual(fits.centres, [100 + 95 + 20, 100 + 95 + 50 + 30]);

    const tall = stackPositions([200, 200], 20, {y: 0, h: 300});
    assert.equal(tall.overflow, true);
    assert.equal(tall.maxScroll, 120);
    assert.deepEqual(tall.centres, [100, 320]);
});

test('hidden items (height 0) take no room in a stack', () => {
    const {total, centres} = stackPositions([40, 0, 40], 10, {y: 0, h: 90}, {align: 'top'});
    assert.equal(total, 90);
    assert.equal(centres[2], 70);
});

test('grid columns follow the width, the item count and the cap', () => {
    assert.equal(gridColumns(6, 300, 160), 1);
    assert.equal(gridColumns(6, 700, 160, 3), 3);
    assert.equal(gridColumns(2, 900, 160, 3), 2);
    assert.equal(gridColumns(0, 900, 160), 1);
});
