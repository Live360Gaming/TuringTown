// Anonymous answers on the TV, for the games where the room judges what people wrote: the prompt, the cards, and the
// strip under a card for what comes out later.
import {HOST_CENTER_X, HOST_WIDTH} from '../../constants.js';
import {drawPlate} from './Plate.js';
import {COLORS, HEX, textStyle} from '../theme.js';

/**
 * The prompt on a gold-edged plate just under the header (however tall the header is). A long prompt shrinks a
 * little before it would push the cards off the screen. Returns the bottom edge of the plate.
 */
export function drawPrompt(scene, text, top = scene.headerBottom + 14) {
    const label = scene.add.text(HOST_CENTER_X, 0, text, textStyle('title', {
        fontSize: '34px', align: 'center', wordWrap: {width: HOST_WIDTH - 260, useAdvancedWrap: true}, strokeThickness: 5,
    })).setOrigin(0.5);
    for (let size = 34; label.height > 130 && size > 24; ) label.setFontSize(size -= 2);
    const h = Math.max(80, label.height + 32);
    label.setY(top + h / 2).setDepth(1);
    drawPlate(scene.add.graphics(), 100, top, HOST_WIDTH - 200, h, {edge: HEX.gold, edgeAlpha: 1, lineWidth: 3, alpha: 0.9, radius: 22});
    return top + h;
}

/** How many cards a grid of `count` has side by side, and their usual height. */
export const columnsFor = count => count <= 4 ? 2 : count <= 6 ? 3 : count <= 8 ? 4 : 5;
export const rowHeight = count => count <= 6 ? 130 : count <= 8 ? 110 : 140;

// Where a two-line caption at the bottom of the TV begins.
export const CAPTION_TOP = 584;

/** The row height, `usual` at most, at which `count` cards from `top` end above a caption: the town cast covers no answer. */
export function rowAboveCaption(count, top, usual, gapY = 0) {
    const rows = Math.ceil(count / columnsFor(count));
    return Math.max(120, Math.min(usual, Math.floor((CAPTION_TOP - top - (rows - 1) * gapY) / rows)));
}

/**
 * Where each answer card goes: one or two big cards side by side, or a grid for more. `gapY` is the space between rows
 * (by default room for a strip under each card) and `rowH` the height of the cards, when the usual one is not wanted.
 * Returns [{x, y, w, h}] for `count` cards whose tops start at `top`.
 */
export function cardSlots(count, top, {gapY = 56, rowH = null} = {}) {
    if (count <= 2) {
        const w = 500, h = Math.max(220, rowH ?? 0), gap = 60;
        const start = HOST_CENTER_X - ((count - 1) * (w + gap)) / 2;
        return Array.from({length: count}, (_, i) => ({x: start + i * (w + gap), y: top + h / 2, w, h}));
    }

    const cols = columnsFor(count);
    const w = cols === 2 ? 480 : cols === 3 ? 360 : cols === 4 ? 280 : 224;
    const h = rowH ?? rowHeight(count);
    const gapX = cols === 5 ? 16 : 24;
    const rows = Math.ceil(count / cols);
    return Array.from({length: count}, (_, i) => {
        const row = Math.floor(i / cols);
        const inRow = row === rows - 1 ? count - row * cols : cols;
        const col = i % cols;
        const start = HOST_CENTER_X - ((inRow - 1) * (w + gapX)) / 2;
        return {x: start + col * (w + gapX), y: top + h / 2 + row * (h + gapY), w, h};
    });
}

/**
 * One answer on a card: the letter, the text (dimmed when nobody answered), and an optional colored edge.
 * A long answer wraps (long words break) and shrinks to stay inside its card. Returns a container centred on the slot.
 */
export function drawAnswerCard(scene, {x, y, w, h}, answer, {edge = HEX.cyan, highlight = false} = {}) {
    const bg = scene.add.graphics()
        .fillStyle(highlight ? HEX.surfaceRaised : HEX.bgDeep, 0.92).fillRoundedRect(-w / 2, -h / 2, w, h, 18)
        .lineStyle(highlight ? 5 : 3, edge, 1).strokeRoundedRect(-w / 2, -h / 2, w, h, 18);
    const letter = scene.add.text(-w / 2 + 22, -h / 2 + 20, answer.id.toUpperCase(), textStyle('meta', {fontSize: '22px', color: COLORS.gold})).setOrigin(0, 0.5);
    let size = h >= 260 ? 38 : h >= 150 ? 30 : 22;
    const text = scene.add.text(0, 8, answer.text, textStyle(answer.missing ? 'body' : 'name', {
        fontSize: `${size}px`, align: 'center', wordWrap: {width: w - 50, useAdvancedWrap: true}, color: answer.missing ? COLORS.textDim : COLORS.text,
    })).setOrigin(0.5);
    const room = h - 44;
    // A full room's narrow cards go a little smaller, so the longest answer still fits.
    const min = w < 260 ? 14 : 16;
    while (text.height > room && size > min) text.setFontSize(--size);
    return scene.add.container(x, y, [bg, letter, text]).setSize(w, h);
}

/** The dark strip under a card, for what comes out after the vote (who wrote it, what it earned). */
export function drawCardFooter(scene, {x, w}, top, h) {
    return drawPlate(scene.add.graphics(), x - w / 2, top, w, h, {edge: null, alpha: 0.88, radius: 14});
}
