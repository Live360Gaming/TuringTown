// Sizes for the player's screen (phone, tablet or laptop), worked out from the visible area. Pure functions, so they
// are unit tested (test/playerMetrics.test.js) and the same rules hold on every player screen.
//
// Size classes:
//  - compact: a short screen (a phone on its side, or any phone with the keyboard up). Smaller header, a wide card,
//    and two columns where a screen has two halves (a question and its answers).
//  - phone:   a narrow, tall screen.
//  - tablet:  everything bigger. The card stays a comfortable column instead of stretching edge to edge.

/** Shortest visible height (CSS px) that still gets the full-size header and spacing. */
export const COMPACT_HEIGHT = 540;
/** Smallest touch target, in CSS px (Apple asks for 44pt, Material for 48dp). */
export const MIN_TOUCH = 48;
/** Smallest body text, in CSS px. Below this phones zoom inputs and readers squint. */
export const MIN_BODY = 16;

const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

/**
 * The card, header and type sizes for a visible area.
 * `area` is {width, height, top?, safe: {top, right, bottom, left}}: width and height of the canvas, `top` the first
 * visible row (non-zero when an iPhone keyboard pans the page) and `safe` the notch margins.
 */
export function measure({width, height, top = 0, safe = {top: 0, right: 0, bottom: 0, left: 0}}) {
    const usableW = Math.max(200, width - safe.left - safe.right);
    const usableH = Math.max(200, height - safe.top - safe.bottom);
    const compact = usableH < COMPACT_HEIGHT;
    const cls = compact ? 'compact' : usableW <= 520 ? 'phone' : 'tablet';

    // The card: a small gutter on phones so the screen is used, a centred column on big screens.
    const gutter = cls === 'tablet' ? 24 : usableW < 360 || compact ? 8 : 12;
    const maxW = cls === 'compact' ? 1000 : cls === 'tablet' ? 640 : 560;
    const maxH = cls === 'tablet' ? 940 : 4000;
    const cardW = Math.min(usableW - 2 * gutter, maxW);
    const cardH = Math.min(usableH - 2 * gutter, maxH);
    const cx = safe.left + usableW / 2;
    const cy = top + safe.top + usableH / 2;

    // One unit (`u`) drives the type and spacing: from the width on a portrait phone, the height on a short screen,
    // never so small that text drops under the floors below, never so big that a laptop looks like a poster.
    const u = compact
        ? clamp(cardH / 380, 0.86, 1.05)
        : clamp(Math.min(cardW / 400, cardH / 720), 0.9, 1.3);

    const px = (size, min) => Math.max(min, Math.round(size * u));
    // A tall phone has room to spare: the words that matter (titles, questions) get bigger rather than float.
    const tall = compact ? 1 : clamp(cardH / (cardW * 1.6), 1, 1.18);
    const type = {
        title: px((compact ? 24 : 28) * tall, 20),
        heading: px(22 * tall, 18),
        body: px(18, MIN_BODY),
        small: px(15, 14),
        button: px(20, 17),
        name: px(compact ? 17 : 19, 15),
        timer: px(compact ? 20 : 24, 18),
    };
    const space = {xs: Math.round(4 * u), sm: Math.round(8 * u), md: Math.round(12 * u), lg: Math.round(18 * u), xl: Math.round(26 * u)};
    const pad = compact ? Math.round(14 * u) : Math.round(18 * u);
    const button = {height: Math.max(MIN_TOUCH, Math.round((compact ? 48 : 56) * u)), minWidth: 120};
    const headerH = compact ? Math.max(MIN_TOUCH + 4, Math.round(50 * u)) : Math.max(60, Math.round(68 * u));
    const columns = compact && cardW >= 560 ? 2 : 1;

    const left = cx - cardW / 2;
    const cardTop = cy - cardH / 2;
    return {
        cls, compact, columns, u,
        width, height, safe,
        cx, cy, left, right: left + cardW, top: cardTop, bottom: cardTop + cardH,
        panelW: cardW, panelH: cardH,
        headerH, pad, type, space, button,
    };
}

/**
 * Splits what is left of the card under the header into the content area and the footer that holds the screen's
 * actions (pinned, so they are always on screen). `footerH` is the height the footer needs (0 for none).
 */
export function regions(m, footerH = 0) {
    const innerW = m.panelW - 2 * m.pad;
    const bodyTop = m.top + m.headerH + m.space.md;
    const footerTop = footerH > 0 ? m.bottom - m.pad - footerH : m.bottom - m.pad;
    const content = {
        x: m.left + m.pad, y: bodyTop, w: innerW,
        h: Math.max(40, footerTop - (footerH > 0 ? m.space.md : 0) - bodyTop),
    };
    content.cx = content.x + content.w / 2;
    const footer = {x: m.left + m.pad, y: footerTop, w: innerW, h: footerH};
    return {content, footer};
}

/**
 * Where a vertical stack of items goes inside a box: each item's centre y, the stack's total height, and whether it
 * overflows (then it scrolls from the top). `heights` are the items' heights, `gap` the space between them.
 */
export function stackPositions(heights, gap, box, {align = 'center'} = {}) {
    const total = heights.reduce((sum, h) => sum + h, 0) + gap * Math.max(0, heights.filter(h => h > 0).length - 1);
    const overflow = total > box.h + 0.5;
    let y = overflow || align === 'top' ? box.y : box.y + (box.h - total) / 2;
    const centres = heights.map(h => {
        if (h <= 0) return y;
        const centre = y + h / 2;
        y += h + gap;
        return centre;
    });
    return {centres, total, overflow, maxScroll: overflow ? total - box.h : 0};
}

/** How many grid columns fit `count` items at least `minCell` wide in `width`, at most `maxCols`. */
export function gridColumns(count, width, minCell, maxCols = 3) {
    if (count <= 0) return 1;
    return clamp(Math.floor(width / minCell), 1, Math.min(maxCols, count));
}

/**
 * The lobby's character picker for `count` faces in a column `width` wide with tiles `cell` px: up to two rows it is a
 * grid (one row if they fit, else two balanced rows, 7 is 4 + 3); with more it is one row that scrolls (`strip`).
 */
export function pickerShape(count, width, cell) {
    const maxCols = Math.max(3, Math.floor(width / cell));
    if (count > maxCols * 2) return {mode: 'strip', cols: count, rows: 1};
    const cols = count <= maxCols ? count : Math.ceil(count / 2);
    return {mode: 'grid', cols, rows: Math.ceil(count / Math.max(cols, 1))};
}
