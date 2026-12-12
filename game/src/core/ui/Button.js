import {COLORS, HEX, textStyle, textResolution} from '../theme.js';

export const BTN = HEX.blue;
const BTN_HOVER = 0x5272d6;
const BTN_DISABLED = HEX.surfaceRaised;
export const PANEL = HEX.surface;
// How far a button's drawing shrinks while it is held down.
const PRESSED_SCALE = 0.94;

/** Lights up a rectangle while the pointer is over it. For cards and chips that are not full buttons. */
export function addHoverFill(rect) {
    return rect
        .on('pointerover', () => rect.setFillStyle(BTN_HOVER))
        .on('pointerout', () => rect.setFillStyle(BTN));
}

// Fill, hover fill and label color for each button variant.
const VARIANTS = {
    primary: {fill: HEX.pink, hover: 0xff86cc, border: 0xffffff, label: COLORS.bgDeep, role: 'button'},
    secondary: {fill: BTN, hover: BTN_HOVER, border: HEX.cyan, label: COLORS.text, role: 'buttonAlt'},
    ghost: {fill: null, hover: HEX.surfaceRaised, border: HEX.border, label: COLORS.text, role: 'buttonAlt'},
    // A choice that is switched on (Ready, a picked game): green, so it reads differently from the pink call to action.
    on: {fill: HEX.green, hover: 0x7dff63, border: 0xffffff, label: COLORS.bgDeep, role: 'button'},
    // A choice that is switched off, drawn over art: a dark plate, so it still reads as a button.
    chip: {fill: HEX.bgDeep, fillAlpha: 0.88, hover: HEX.surfaceRaised, border: HEX.cyan, borderAlpha: 0.7, label: COLORS.text, role: 'buttonAlt'},
};

/**
 * Rounded label button. Returns a container (with setEnabled/setLabel/setVariant/resize) so it can be grouped into
 * panels. `variant` is 'primary' (pink, for the one main action), 'secondary' (blue, the default), 'ghost', 'on' or
 * 'chip'. The label shrinks (then ends in "…") to fit the button, so a long label never spills out.
 */
export function createTextButton(scene, x, y, label, onClick, {width = 300, height = 70, fontSize = '32px', variant = 'secondary'} = {}) {
    let look = VARIANTS[variant] ?? VARIANTS.secondary;
    let enabled = true;
    let hover = false;
    let size = {width, height, font: parseInt(fontSize, 10) || 32};
    let full = label;

    const gfx = scene.add.graphics();
    const draw = () => {
        const {width: w, height: h} = size;
        const radius = Math.min(18, h / 2);
        gfx.clear();
        const fill = !enabled ? BTN_DISABLED : hover ? look.hover : look.fill;
        if (fill !== null) gfx.fillStyle(fill, hover || !enabled ? 1 : look.fillAlpha ?? 1).fillRoundedRect(-w / 2, -h / 2, w, h, radius);
        else if (hover && enabled) gfx.fillStyle(look.hover, 1).fillRoundedRect(-w / 2, -h / 2, w, h, radius);
        gfx.lineStyle(2, enabled ? look.border : HEX.border, enabled ? look.borderAlpha ?? 1 : 0.6)
            .strokeRoundedRect(-w / 2, -h / 2, w, h, radius);
    };

    // Held down: the drawing and the label squash a little (not the hit zone, which stays put), so a tap is felt at
    // once. It is a state, not an animation, so it shows under reduced motion too. The action still waits for release.
    const press = on => {
        const scale = on ? PRESSED_SCALE : 1;
        gfx.setScale(scale);
        text.setScale(scale);
    };
    // The hit area is a zone, so it stays rectangular and at least as big as the drawn button.
    const hit = scene.add.zone(0, 0, width, height)
        .setInteractive({useHandCursor: true})
        .on('pointerover', () => { hover = true; draw(); })
        .on('pointerout', () => { hover = false; press(false); draw(); })
        .on('pointerdown', () => { if (enabled) press(true); })
        .on('pointerup', () => {
            press(false);
            if (enabled && button.visible) onClick();
        });
    const text = scene.add.text(0, 0, label, textStyle(look.role, {fontSize, color: look.label})).setOrigin(0.5)
        .setResolution(textResolution());
    const button = scene.add.container(x, y, [gfx, hit, text]);

    // Shrinks the label to the button's inner width, down to 70% of its size, then cuts it with an ellipsis.
    // Every size tried redraws the label, so the size is guessed from one measurement (width grows with it) and the cut
    // is found by halving rather than one letter at a time.
    const fitLabel = () => {
        const room = size.width - Math.min(28, size.height * 0.5);
        text.setText(full);
        text.setFontSize(size.font);
        if (text.width <= room) return;
        const floor = Math.max(12, Math.round(size.font * 0.7));
        let px = Math.max(floor, Math.min(size.font - 1, Math.floor(size.font * room / text.width)));
        text.setFontSize(px);
        while (text.width > room && px > floor) text.setFontSize(--px);
        if (text.width <= room) return;
        const cutAt = n => text.setText(`${full.slice(0, n).trimEnd()}…`);
        let lo = 1, hi = full.length - 1, best = 1;
        while (lo <= hi) {
            const mid = (lo + hi) >> 1;
            cutAt(mid);
            if (text.width <= room) { best = mid; lo = mid + 1; } else hi = mid - 1;
        }
        cutAt(best);
    };
    const restyle = () => {
        text.setStyle(textStyle(look.role, {fontSize: `${size.font}px`, color: enabled ? look.label : COLORS.textDim}))
            .setAlpha(enabled ? 1 : 0.5);
        fitLabel();
        draw();
    };
    restyle();

    button.setEnabled = on => {
        // Called on every roster or room push; restyling redraws the label, so only when it changes.
        if (on === enabled) return button;
        enabled = on;
        hit.input.cursor = on ? 'pointer' : 'default';
        restyle();
        return button;
    };
    button.setLabel = value => {
        full = value;
        fitLabel();
        return button;
    };
    button.setVariant = name => {
        const next = VARIANTS[name] ?? VARIANTS.secondary;
        if (next === look) return button;
        look = next;
        restyle();
        return button;
    };
    /** Resizes the drawn button, its hit area and its label, so layouts size buttons instead of scaling them. */
    button.resize = (w, h, fontPx = size.font) => {
        const next = {width: Math.round(w), height: Math.round(h), font: Math.round(fontPx)};
        // Layouts resize every button on every pass (each viewport step while a phone keyboard slides); an unchanged
        // size needs no new label or drawing.
        if (next.width === size.width && next.height === size.height && next.font === size.font) {
            button.setScale(1);
            press(false);
            return button;
        }
        size = next;
        hit.setSize(size.width, size.height);
        hit.input.hitArea.setTo(0, 0, size.width, size.height);
        button.setScale(1);
        press(false);
        restyle();
        return button;
    };
    return button;
}
