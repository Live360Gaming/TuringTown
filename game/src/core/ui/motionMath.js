/**
 * The timing math behind core/ui/motion.js, kept free of Phaser so it can be unit tested: when each item of a group
 * starts, what a counting number shows at a moment, and how long a whole sequence lasts.
 *
 * Budgets every screen keeps to: an entrance has settled within ENTRANCE_MS, a staged reveal within REVEAL_MS.
 */

export const ENTRANCE_MS = 1200;
export const REVEAL_MS = 2000;

/**
 * The start delay of each of `count` items that come in one after another, `step` ms apart after `start`. A long list
 * is squeezed so the last one still finishes (start + delay + duration) within `budget`: a crowded room comes in
 * faster, never later.
 */
export function staggerDelays(count, {start = 0, step = 80, duration = 0, budget = ENTRANCE_MS} = {}) {
    if (count <= 0) return [];
    const room = Math.max(0, budget - start - duration);
    const gap = count > 1 ? Math.min(step, room / (count - 1)) : 0;
    return Array.from({length: count}, (_, i) => Math.round(start + i * gap));
}

/** Cubic ease out: quick at first, slowing to a stop. */
export const easeOut = t => 1 - Math.pow(1 - t, 3);

/**
 * What a number counting from `from` to `to` shows at progress `t` (0 to 1): whole numbers only, and exactly `to` at
 * the end, so the last frame is never off by one.
 */
export function countUpValue(from, to, t) {
    if (t >= 1) return to;
    if (t <= 0) return from;
    return Math.round(from + (to - from) * easeOut(t));
}

/** How long a sequence of steps ({delay, duration}) takes from its start until the last one ends. */
export function sequenceLength(steps) {
    return steps.reduce((end, {delay = 0, duration = 0}) => Math.max(end, delay + duration), 0);
}
