import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';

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

/**
 * Where each answer card goes: two big cards side by side for a matchup, or a grid for the Last Bit.
 * Returns [{x, y, w, h}] for `count` cards whose tops start at `top`.
 */
export function cardSlots(count, top) {
    if (count <= 2) {
        const w = 500, h = 220, gap = 60;
        const start = HOST_CENTER_X - ((count - 1) * (w + gap)) / 2;
        return Array.from({length: count}, (_, i) => ({x: start + i * (w + gap), y: top + h / 2, w, h}));
    }

    const cols = count <= 4 ? 2 : count <= 6 ? 3 : 4;
    const w = cols === 2 ? 480 : cols === 3 ? 360 : 280;
    const h = count <= 6 ? 130 : 110;
    // Room under each card for its author and points once the vote is over.
    const gapX = 24, gapY = 56;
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
    let size = h >= 200 ? 30 : 22;
    const text = scene.add.text(0, 8, answer.text, textStyle(answer.missing ? 'body' : 'name', {
        fontSize: `${size}px`, align: 'center', wordWrap: {width: w - 50, useAdvancedWrap: true}, color: answer.missing ? COLORS.textDim : COLORS.text,
    })).setOrigin(0.5);
    const room = h - 44;
    while (text.height > room && size > 16) text.setFontSize(--size);
    return scene.add.container(x, y, [bg, letter, text]).setSize(w, h);
}

/** The dark strip under a card that holds its author and points after the vote. */
export function drawCardFooter(scene, {x, w}, top, h) {
    return drawPlate(scene.add.graphics(), x - w / 2, top, w, h, {edge: null, alpha: 0.88, radius: 14});
}
