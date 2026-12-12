import {COLORS, HEX, textStyle, textResolution} from '../theme.js';

// Dark rounded plates behind text, so words stay readable over busy art (TV) or stand out as a card (phone).

const PLATE = {fill: HEX.bgDeep, alpha: 0.86, edge: HEX.cyan, edgeAlpha: 0.55, radius: 16, lineWidth: 2};

/** Draws a plate into `graphics` (cleared first). `look` overrides the default dark plate with a cyan edge. */
export function drawPlate(graphics, x, y, w, h, look = {}) {
    const p = {...PLATE, ...look};
    graphics.clear().fillStyle(p.fill, p.alpha).fillRoundedRect(x, y, w, h, p.radius);
    if (p.edge != null) graphics.lineStyle(p.lineWidth, p.edge, p.edgeAlpha).strokeRoundedRect(x, y, w, h, p.radius);
    return graphics;
}

/** A plate sized around a text object (centred on it), drawn just under it. Call again after the text changes. */
export function plateBehind(graphics, text, {padX = 18, padY = 10, ...look} = {}) {
    if (!text.visible || !text.text) {
        graphics.clear();
        return graphics;
    }
    const b = text.getBounds();
    drawPlate(graphics, b.x - padX, b.y - padY, b.width + 2 * padX, b.height + 2 * padY, look);
    // Same depth as the text: the plate was added first, so it draws underneath.
    graphics.setDepth(text.depth ?? 0);
    return graphics;
}

/**
 * A text on its own plate, as one container centred on (0, 0): a card for a quote, a question or a label.
 * `relayout(width, fontSize)` wraps the text to the plate's inner width (long words break) and resizes the plate;
 * the container's `layoutHeight` is then its full height. `setText` changes the words (call relayout after).
 */
export function createPlatedText(scene, text, {role = 'body', style = {}, look = {}, pad = 14, fitWidth = false} = {}) {
    const plate = scene.add.graphics();
    const label = scene.add.text(0, 0, text, textStyle(role, {color: COLORS.text, align: 'center', ...style, wordWrap: {width: 200, useAdvancedWrap: true}}))
        .setOrigin(0.5).setResolution(textResolution());
    const card = scene.add.container(0, 0, [plate, label]);
    card.label = label;
    card.relayout = (width, fontSize) => {
        if (fontSize) label.setFontSize(fontSize);
        label.setWordWrapWidth(Math.max(40, width - 2 * pad), true);
        // A short text on a TV can hug its words instead of spanning the full width.
        const w = fitWidth ? Math.min(width, label.width + 2 * pad) : width;
        const h = label.height + 2 * pad * 0.8;
        drawPlate(plate, -w / 2, -h / 2, w, h, look);
        card.setSize(w, h);
        card.layoutHeight = h;
        card.layoutWidth = w;
        return card;
    };
    card.setText = value => {
        label.setText(value);
        return card;
    };
    card.relayout(400);
    return card;
}
