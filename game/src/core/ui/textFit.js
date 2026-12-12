// Fitting a one-line text into a width. Every size or text tried makes Phaser redraw the text, so both helpers measure as
// few times as they can. They work on anything with setFontSize/setText and a `width` (a Phaser text, or a stand-in
// in the tests), so this file needs no Phaser.

/**
 * Shrinks `text` from `size` px toward `min` (in steps of `step`) until it is no wider than `maxWidth`. The first
 * measurement guesses the size (width grows with the font size) and it only steps down from there. Returns whether it
 * fits.
 */
export function shrinkToFit(text, maxWidth, size, min, step = 1) {
    text.setFontSize(size);
    if (text.width <= maxWidth) return true;
    const guess = size * maxWidth / text.width;
    let px = Math.max(min, size - step * Math.max(1, Math.ceil((size - guess) / step)));
    text.setFontSize(px);
    while (text.width > maxWidth && px - step >= min) text.setFontSize(px -= step);
    return text.width <= maxWidth;
}

/** Sets `text` to the longest start of `full` that fits in `maxWidth` with "…" after it (found by halving). */
export function cutToFit(text, full, maxWidth) {
    const cutAt = n => text.setText(`${full.slice(0, n).trimEnd()}…`);
    let lo = 1, hi = full.length - 1, best = 1;
    while (lo <= hi) {
        const mid = (lo + hi) >> 1;
        cutAt(mid);
        if (text.width <= maxWidth) {
            best = mid;
            lo = mid + 1;
        } else {
            hi = mid - 1;
        }
    }
    cutAt(best);
}

/** Shrinks `text` (showing `full`) to fit, and cuts it with "…" if it is still too wide at `min`. */
export function fitOneLine(text, full, maxWidth, size, min, step = 1) {
    text.setText(full);
    if (!shrinkToFit(text, maxWidth, size, min, step)) cutToFit(text, full, maxWidth);
}

/**
 * Sets a wrapping text's font size and wrap width (advanced wrap, so long words break), each only when it changed:
 * Phaser redraws the text on every such call, even an unchanged one, and layouts run on every viewport step and update.
 */
export function setTextBox(text, fontSize, width) {
    const px = typeof fontSize === 'number' ? `${fontSize}px` : fontSize;
    if (text.style.fontSize !== px) text.setFontSize(px);
    if (text.style.wordWrapWidth !== width || !text.style.wordWrapUseAdvanced) text.setWordWrapWidth(width, true);
    return text;
}
