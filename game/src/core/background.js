/**
 * Keeps the TV's game running while its window is not in front: another window has focus, another tab is showing, or
 * the window is minimised. Phones never use it (a phone in a pocket should rest).
 *
 * Without it, losing focus suspends the audio (Phaser's `pauseOnBlur`) and a hidden tab stops requestAnimationFrame,
 * so the game loop stops. Everything that follows the loop stops with it: the screen's own timers (the TV tutorial),
 * music fades, and the end of a narration line, which is when the TV tells the server a transition is done.
 *
 *  - Blur: `sound.pauseOnBlur` is turned off, so the music and narration keep playing.
 *  - Hidden: the animation-frame loop is put to sleep and a plain timer steps the game with the real time that passed
 *    (`smoothStep` off, or Phaser would treat each long step as a glitch). Browsers run such a timer about once a second
 *    in a hidden tab, which is enough. On visible, the normal loop comes back.
 *
 * The server never waits on the TV for long: every acknowledgement has a deadline (see docs/game-flow.md), so even a
 * frozen tab only makes the game a little slower, never stuck. Browsers may still throttle harder: Chrome runs timers
 * once a minute in a tab hidden for over 5 minutes that has been silent, and a discarded or frozen tab, or a sleeping
 * computer, runs nothing at all.
 *
 * `keepRunning(game)` is safe to call twice (the second call shares the first) and returns `release()`, which puts
 * everything back as it was, whether the page is hidden or not at that moment.
 */
// HIDDEN and VISIBLE (3.80); named here so this file runs without Phaser in the unit tests.
const HIDDEN = 'hidden';
const VISIBLE = 'visible';
const STEP_MS = 250;
const active = new WeakMap();

export function keepRunning(game, {
    setTimer = (fn, ms) => setInterval(fn, ms),
    clearTimer = id => clearInterval(id),
    now = () => performance.now(),
    isHidden = () => typeof document !== 'undefined' && document.hidden,
} = {}) {
    const existing = active.get(game);
    if (existing) return existing.release;

    const loop = game.loop;
    const saved = {pauseOnBlur: game.sound?.pauseOnBlur, smoothStep: loop.smoothStep};
    let timer = null;

    if (game.sound && 'pauseOnBlur' in game.sound) game.sound.pauseOnBlur = false;

    const onHidden = () => {
        if (timer !== null) return;
        loop.sleep();
        loop.smoothStep = false;
        timer = setTimer(() => loop.step(now()), STEP_MS);
    };
    const onVisible = () => {
        if (timer === null) return;
        clearTimer(timer);
        timer = null;
        loop.smoothStep = saved.smoothStep;
        loop.wake(true);
    };

    game.events.on(HIDDEN, onHidden);
    game.events.on(VISIBLE, onVisible);
    // Attached while already hidden (rare): start stepping now.
    if (isHidden()) onHidden();

    const release = () => {
        if (active.get(game)?.release !== release) return;
        active.delete(game);
        game.events.off(HIDDEN, onHidden);
        game.events.off(VISIBLE, onVisible);
        if (timer !== null) {
            clearTimer(timer);
            timer = null;
            loop.smoothStep = saved.smoothStep;
            // Back to the animation-frame loop; the browser runs it again once the page is shown.
            loop.wake(true);
        }
        if (game.sound && saved.pauseOnBlur !== undefined) game.sound.pauseOnBlur = saved.pauseOnBlur;
    };
    active.set(game, {release});
    return release;
}
