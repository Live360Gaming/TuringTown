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

