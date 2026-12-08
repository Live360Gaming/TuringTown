/**
 * One visit of a scene: a fresh token every time the scene starts, dead once it shuts down.
 *
 * Phaser reuses a scene object when it starts again, so a flag on the scene (`this.closed = false` in create) makes
 * an operation that began on an earlier visit look current again. Each operation keeps the token of the visit it
 * started on instead, and checks `visit.live` after every await, in catch and finally, and in its timer callbacks.
 */
export function beginVisit(scene) {
    const visit = {live: true};
    scene.events.once('shutdown', () => { visit.live = false; });
    return visit;
}

/** Marks a result that arrived after its visit ended. */
export const STALE = Symbol('stale');

/**
 * Waits for `promise` on behalf of `visit`: its value or error, or STALE (never an error) once the visit has ended,
 * so a late reply can neither update nor report on a screen that has moved on.
 */
export async function guard(visit, promise) {
    try {
        const value = await promise;
        return visit.live ? value : STALE;
    } catch (err) {
        if (!visit.live) return STALE;
        throw err;
    }
}

/** Runs `fn` after `ms` only while `visit` lives; the timer is cleared when the visit ends. */
export function later(visit, scene, ms, fn) {
    const timer = scene.time.delayedCall(ms, () => { if (visit.live) fn(); });
    return timer;
}
