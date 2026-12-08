import {HOST_CENTER_X, HOST_WIDTH} from '../../../../constants.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';

const EDGES = [HEX.cyan, HEX.pink, HEX.gold, HEX.green];

/** "Question 3 of 10 · Movies". */
function questionTitle({index = 0, count = 0, category = ''}) {
    return `Question ${index + 1} of ${count} · ${category}`;
}

/**
 * The header for a question: the number and category as the title, and "DOUBLE POINTS!" on the line under it when
 * it is, so the title stays short enough to read from the couch.
 */
export function showQuestionHeader(scene, data) {
    scene.setTitle(questionTitle(data));
    if (data.double) scene.setInstruction('DOUBLE POINTS!');
    scene.instructionText.setColor(data.double ? COLORS.gold : COLORS.text);
}

/** The question on a gold-edged plate under the header. A long question shrinks a little. Returns its bottom edge. */
export function drawQuestion(scene, text, top = scene.headerBottom + 14) {
    const label = scene.add.text(HOST_CENTER_X, 0, text, textStyle('title', {
        fontSize: '34px', align: 'center', wordWrap: {width: HOST_WIDTH - 280, useAdvancedWrap: true}, strokeThickness: 5,
    })).setOrigin(0.5).setDepth(1);
    for (let size = 34; label.height > 140 && size > 24; ) label.setFontSize(size -= 2);
    const h = Math.max(96, label.height + 40);
    label.setY(top + h / 2);
    drawPlate(scene.add.graphics(), 110, top, HOST_WIDTH - 220, h, {edge: HEX.gold, edgeAlpha: 1, lineWidth: 3, alpha: 0.9, radius: 22});
    return top + h;
}

/**
 * The four answers in a 2x2 grid under `top`. `mark(option)` may return 'right', 'wrong' or 'dim' to color a card.
 * Returns the cards (containers), in option order.
 */
export function drawOptions(scene, options, top, mark = () => null) {
    const w = 500, h = 92, gapX = 30, gapY = 22;
    return options.map((option, i) => {
        const x = HOST_CENTER_X + (i % 2 === 0 ? -1 : 1) * (w + gapX) / 2;
        const y = top + h / 2 + Math.floor(i / 2) * (h + gapY);
        const state = mark(option);
        const edge = state === 'right' ? HEX.green : state === 'wrong' ? HEX.danger : EDGES[i % EDGES.length];
        const bg = scene.add.graphics()
            .fillStyle(state === 'right' ? HEX.surfaceRaised : HEX.bgDeep, 0.92).fillRoundedRect(-w / 2, -h / 2, w, h, 18)
            .lineStyle(state ? 5 : 3, edge, 1).strokeRoundedRect(-w / 2, -h / 2, w, h, 18);
        const letter = scene.add.text(-w / 2 + 26, 0, option.id.toUpperCase(), textStyle('title', {fontSize: '30px', color: COLORS.gold}))
            .setOrigin(0.5);
        let size = 28;
        const text = scene.add.text(14, 0, option.text, textStyle('name', {
            fontSize: `${size}px`, align: 'center', wordWrap: {width: w - 90, useAdvancedWrap: true},
            color: state === 'dim' ? COLORS.textDim : COLORS.text,
        })).setOrigin(0.5);
        while (text.height > h - 16 && size > 18) text.setFontSize(--size);
        return scene.add.container(x, y, [bg, letter, text]).setAlpha(state === 'dim' ? 0.55 : 1);
    });
}

/** One dark plate around a group of texts (the lines under the board), drawn under them. */
export function plateAround(scene, texts, {padX = 24, padY = 10} = {}) {
    const shown = texts.filter(t => t.visible && t.text);
    if (!shown.length) return null;
    const bounds = shown.map(t => t.getBounds());
    const x = Math.min(...bounds.map(b => b.x)), y = Math.min(...bounds.map(b => b.y));
    const right = Math.max(...bounds.map(b => b.right)), bottom = Math.max(...bounds.map(b => b.bottom));
    const plate = drawPlate(scene.add.graphics(), x - padX, y - padY, right - x + 2 * padX, bottom - y + 2 * padY);
    // Above the art (depth 0), under the words.
    plate.setDepth(1);
    shown.forEach(t => t.setDepth(Math.max(t.depth, 2)));
    return plate;
}
