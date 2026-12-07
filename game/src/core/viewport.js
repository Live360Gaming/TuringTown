// The part of the page the player can actually see. On Android the page itself shrinks when the keyboard opens
// (index.html asks for `interactive-widget=resizes-content`), so Phaser's resize is enough there. iOS keeps the page
// and only shrinks the *visual* viewport, panning it to the focused box; this module reports that visible band so a
// screen can keep its text box and Send button above the keyboard.

/** {top, height, keyboard}: the visible band in page coordinates, and how much the keyboard covers (0 if none). */
export function visibleArea(fallbackHeight) {
    const vv = typeof window !== 'undefined' ? window.visualViewport : null;
    const pageH = fallbackHeight ?? (typeof window !== 'undefined' ? window.innerHeight : 0);
    if (!vv) return {top: 0, height: pageH, keyboard: 0};
    const covered = Math.max(0, pageH - (vv.height + vv.offsetTop));
    // A few px of difference is browser chrome settling, not a keyboard.
    if (covered < 80 && vv.offsetTop < 1) return {top: 0, height: pageH, keyboard: 0};
    return {top: Math.max(0, vv.offsetTop), height: Math.min(pageH, vv.height), keyboard: covered};
}

/** Calls `onChange` (at most once a frame) when the visible band moves or resizes. Returns the unsubscribe. */
export function watchViewport(onChange) {
    const vv = typeof window !== 'undefined' ? window.visualViewport : null;
    if (!vv) return () => {};
    let queued = false;
    const fire = () => {
        if (queued) return;
        queued = true;
        requestAnimationFrame(() => {
            queued = false;
            onChange();
        });
    };
    vv.addEventListener('resize', fire);
    vv.addEventListener('scroll', fire);
    return () => {
        vv.removeEventListener('resize', fire);
        vv.removeEventListener('scroll', fire);
    };
}
