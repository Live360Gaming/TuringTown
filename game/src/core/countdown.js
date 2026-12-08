import {listen} from './stage/listen.js';

/** 75000 -> "1:15" */
export function formatMs(ms) {
    const seconds = Math.ceil(ms / 1000);
    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

/** The timer turns gold at 30 s left and pink at 10 s, when it also pulses each second. */
export const SOON_MS = 30000;
export const URGENT_MS = 10000;

/** How pressing the time left is: 'none' (no deadline), 'calm', 'soon' or 'urgent'. */
export function urgency(ms) {
    if (ms === null) return 'none';
    return ms > SOON_MS ? 'calm' : ms > URGENT_MS ? 'soon' : 'urgent';
}

/** The whole second the timer shows for `ms` (null without a deadline): the tick fires when this changes. */
export function shownSecond(ms) {
    return ms === null ? null : Math.ceil(ms / 1000);
}

/**
 * Keeps `text` showing how long is left in the current stage, using the server's clock (see GameSession.msLeft),
 * so every screen in the room counts down together. Empty when the stage has no deadline. `onTick(ms)` is called
 * whenever the shown second changes (and once at the start), from the scene's own clock: a hidden screen neither
 * queues ticks nor catches up with a burst of them.
 */
export function attachCountdown(scene, session, text, {onTick} = {}) {
    let shown;
    const update = () => {
        const ms = session.msLeft();
        text.setText(ms === null ? '' : formatMs(ms));
        const second = shownSecond(ms);
        if (second === shown) return;
        shown = second;
        onTick?.(ms);
    };

    // The scene's clock is cleaned up with the scene, so only the session listener needs removing.
    scene.time.addEvent({delay: 250, loop: true, callback: update});
    listen(scene, session, 'state', update);

    update();
    return update;
}
