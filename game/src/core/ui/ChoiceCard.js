import {addHoverFill, BTN} from './Button.js';
import {COLORS, HEX, textStyle, textResolution} from '../theme.js';
import {pulse} from './motion.js';

const PICKED = HEX.green;
// The card's fill while a finger is on it.
const PRESSED = 0x2c4bb0;

/**
 * A tappable card with a wrapped label: a category, a trivia answer, a funny answer to vote for. One container
 * centred on (0, 0). `size(w, m)` wraps the label to the width (long words break) and grows the card to fit it, at
 * least a thumb tall; `setPicked` draws the green outline. `onTap` goes through the screen's scroll area, so a drag
 * that scrolls the list never picks a card.
 */
export function createChoiceCard(scene, label, onTap, {dim = false, align = 'center'} = {}) {
    const bg = scene.add.rectangle(0, 0, 10, 10, BTN).setStrokeStyle(3, 0xffffff);
    const text = scene.add.text(0, 0, label, textStyle('name', {
        color: dim ? COLORS.textDim : COLORS.text, align, wordWrap: {width: 200, useAdvancedWrap: true},
    })).setOrigin(0.5).setResolution(textResolution());
    const card = scene.add.container(0, 0, [bg, text]);
    card.bg = bg;
    card.label = text;

    if (onTap && !dim) {
        bg.setInteractive({useHandCursor: true});
        addHoverFill(bg);
        // Darker while held, so the tap is felt before the server answers.
        bg.on('pointerdown', () => bg.setFillStyle(PRESSED)).on('pointerup', () => bg.setFillStyle(BTN));
        (scene.scroller ? scene.scroller.tap(bg, onTap) : bg.on('pointerup', onTap));
    } else if (dim) {
        bg.setAlpha(0.5);
    }

    card.size = (w, m, {fontSize = m.type.body, minH = m.button.height + 8} = {}) => {
        const pad = Math.round(14 * m.u);
        text.setFontSize(fontSize).setWordWrapWidth(w - 2 * pad, true);
        const h = Math.max(minH, Math.round(text.height + 2 * pad * 0.8));
        bg.setSize(w, h);
        bg.input?.hitArea.setTo(0, 0, w, h);
        card.setSize(w, h);
        card.layoutHeight = h;
        return card;
    };
    let picked = false;
    card.setPicked = on => {
        bg.setStrokeStyle(on ? 6 : 3, on ? PICKED : 0xffffff);
        // A small pop when it becomes the pick (not on every redraw that keeps it picked).
        if (on && !picked) pulse(scene, card, {scale: 1.05});
        picked = on;
        return card;
    };
    return card;
}

/** The height `layoutCardGrid` will need for these cards at this width, so a screen can share out its room first. */
export function cardGridHeight(cards, width, cols, m, opts = {}) {
    const gap = m.space.md;
    const w = (width - (cols - 1) * gap) / cols;
    cards.forEach(card => card.size(w, m, opts));
    let total = 0;
    for (let i = 0; i < cards.length; i += cols) total += Math.max(...cards.slice(i, i + cols).map(c => c.layoutHeight)) + gap;
    return Math.max(0, total - gap);
}

/**
 * Lays cards out in a grid of `cols` columns inside `box` through the screen's scroll area (rows scroll when they do
 * not fit). Cards in a row share the row's tallest height. Returns the stack's total height.
 */
export function layoutCardGrid(stage, cards, box, cols, m, opts = {}) {
    const gap = m.space.md;
    const w = (box.w - (cols - 1) * gap) / cols;
    cards.forEach(card => card.size(w, m, opts));
    const rows = [];
    for (let i = 0; i < cards.length; i += cols) {
        const inRow = cards.slice(i, i + cols);
        const h = Math.max(...inRow.map(c => c.layoutHeight));
        // Equal heights across the row, so the grid stays tidy.
        inRow.forEach(c => c.size(w, m, {...opts, minH: h}));
        rows.push({cards: inRow, h});
    }
    const anchors = rows.map(row => {
        const anchor = stage.add.zone(0, 0, 1, 1);
        anchor.layoutHeight = row.h;
        return anchor;
    });
    const total = stage.stack([...(opts.before ?? []), ...anchors.map((obj, i) => ({obj, height: rows[i].h})), ...(opts.after ?? [])], box, {gap, ...(opts.stack ?? {})});
    rows.forEach((row, r) => {
        const y = anchors[r].y;
        const rowW = row.cards.length * w + (row.cards.length - 1) * gap;
        const start = box.x + (box.w - rowW) / 2;
        row.cards.forEach((card, i) => card.setPosition(start + w / 2 + i * (w + gap), y));
        stage.scroller.add(row.cards);
        anchors[r].destroy();
    });
    return total;
}
