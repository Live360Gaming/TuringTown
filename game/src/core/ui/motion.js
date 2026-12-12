import {prefersReducedMotion} from '../theme.js';
import {countUpValue} from './motionMath.js';

/**
 * The game's small animations, all through one door so they keep the same rules:
 *
 * - Reduced motion, or a scene that is not running (paused, asleep, shut down), draws the final state at once and
 *   makes no tween.
 * - Every helper writes its final state itself, when it completes and when its `snap()` is called, so nothing is
 *   ever left half way. `onComplete` is cosmetic only: no game logic may wait for an animation.
 * - Only scale and alpha move (a layout never shifts under a tap), and delays are absolute from the call. The one
 *   exception is knockOut, a crash on the TV, where nothing is tapped.
 * - The tweens belong to the scene, so leaving the screen kills them.
 *
 * Tweens made here carry `ttMotion` (and `ttLoop` when they run until stopped), with `ttBorn`, so the UI audit can
 * check that none exist under reduced motion and that none overruns its budget (see motionMath.js).
 */

// Phaser.Scenes.RUNNING; read as a number so this file needs no Phaser import.
const RUNNING = 5;

/** True when this scene should not animate now: the player asked for less motion, or nobody sees the scene move. */
export function still(scene) {
    return prefersReducedMotion() || (scene.sys?.settings?.status ?? RUNNING) > RUNNING;
}

const now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());

function tag(tween, loop) {
    tween.ttMotion = true;
    tween.ttLoop = loop;
    tween.ttBorn = now();
    return tween;
}

const done = {tween: null, snap() {}};

/**
 * One animation per object at a time: the one still running is snapped to its end first, so the next one starts from
 * the object's real resting size and not from half way through a swell.
 */
function own(target, start) {
    target.ttMotionHandle?.snap();
    const handle = start();
    target.ttMotionHandle = handle;
    return handle;
}

/**
 * A tween under the rules above: `final()` puts the targets in their end state. Under reduced motion only `final()`
 * runs (and a `loop` makes nothing at all). Returns {tween, snap()}.
 */
export function animate(scene, config, {final = () => {}, loop = false} = {}) {
    // Nothing to move (Phaser cannot make a tween without targets): only the end state.
    if (still(scene) || !config.targets) {
        if (!loop) final();
        return done;
    }
    const {onComplete} = config;
    const tween = tag(scene.tweens.add({
        ...config,
        onComplete: (...args) => {
            final();
            onComplete?.(...args);
        },
    }), loop);
    return {
        tween,
        snap() {
            if (tween.isDestroyed?.()) return;
            tween.remove();
            final();
        },
    };
}

/** Grows `target` in from a little smaller and transparent to the scale and alpha it has now. */
export function popIn(scene, target, {delay = 0, duration = 260, from = 0.6} = {}) {
    return own(target, () => {
        const end = {scaleX: target.scaleX, scaleY: target.scaleY, alpha: target.alpha};
        const final = () => target.active !== false && target.setScale(end.scaleX, end.scaleY).setAlpha(end.alpha);
        if (still(scene)) return animate(scene, {}, {final});
        target.setScale(end.scaleX * from, end.scaleY * from).setAlpha(0);
        return animate(scene, {targets: target, ...end, delay, duration, ease: 'Back.easeOut'}, {final});
    });
}

/**
 * Fades `targets` (one or a list) in from transparent to the alpha they have now. A plated TV text (HostStage.platedText)
 * brings its plate along. Alpha only, so it suits things that must not change size, such as a plate drawn around text.
 */
export function fadeIn(scene, targets, {delay = 0, duration = 240} = {}) {
    const list = [targets].flat().filter(Boolean).flatMap(t => (t.plate ? [t, t.plate] : [t]));
    const ends = list.map(t => t.alpha);
    // Straight to the property, past platedText's setAlpha (which would also set the plate's).
    const final = () => list.forEach((t, i) => { if (t.active !== false) t.alpha = ends[i]; });
    if (!list.length || still(scene)) return animate(scene, {}, {final});
    list.forEach(t => { t.alpha = 0; });
    return animate(scene, {targets: list, alpha: (target, key, value, i) => ends[i], delay, duration, ease: 'Sine.easeOut'}, {final});
}

/** A quick swell and back, to say "this just changed". */
export function pulse(scene, target, {scale = 1.08, duration = 160, delay = 0} = {}) {
    return own(target, () => {
        const end = {scaleX: target.scaleX, scaleY: target.scaleY};
        const final = () => target.active !== false && target.setScale(end.scaleX, end.scaleY);
        return animate(scene, {targets: target, scaleX: end.scaleX * scale, scaleY: end.scaleY * scale, duration, delay,
            yoyo: true, ease: 'Sine.easeOut'}, {final});
    });
}

/**
 * Moves a number from `from` to `to`, calling `onValue(v)` on every frame (eased, and exactly `to` at the end, or at
 * once under reduced motion). `round` keeps it to whole numbers. For a bar or a count that is drawn, not tweened.
 */
export function animateValue(scene, from, to, onValue, {duration = 400, delay = 0, round = false} = {}) {
    const final = () => onValue(to);
    if (from === to || still(scene)) {
        final();
        return done;
    }
    const at = t => (round ? countUpValue(from, to, t) : t >= 1 ? to : from + (to - from) * (1 - Math.pow(1 - t, 3)));
    onValue(from);
    const tween = tag(scene.tweens.addCounter({
        from: 0, to: 1, duration, delay,
        onUpdate: counter => onValue(at(counter.getValue())),
        onComplete: final,
    }), false);
    return {
        tween,
        snap() {
            if (tween.isDestroyed?.()) return;
            tween.remove();
            final();
        },
    };
}

/**
 * Counts a text object's number from `from` up (or down) to `to`. `format` turns the number into the text. The text
 * shows `format(to)` at the end, and at once under reduced motion.
 */
export function countUp(scene, text, from, to, {duration = 900, delay = 0, format = String} = {}) {
    return animateValue(scene, from, to, v => { if (text.active !== false) text.setText(format(v)); }, {duration, delay, round: true});
}

/**
 * A ring of dots that pop out around (x, y) and fade: a small celebration. The dots are placed where they end and
 * only grow and fade. Nothing is drawn under reduced motion (the final state is "gone").
 */
export function burst(scene, x, y, {count = 10, radius = 60, colors = [0xffffff], size = 6, depth = 10, delay = 0} = {}) {
    if (still(scene)) return done;
    const dots = Array.from({length: count}, (_, i) => {
        const angle = (i / count) * Math.PI * 2;
        return scene.add.circle(x + Math.cos(angle) * radius, y + Math.sin(angle) * radius, size, colors[i % colors.length])
            .setDepth(depth).setScale(0.2).setAlpha(1);
    });
    const final = () => dots.forEach(dot => dot.destroy());
    return animate(scene, {targets: dots, scale: 1.2, alpha: 0, duration: 600, delay, ease: 'Cubic.easeOut'}, {final});
}

/**
 * A crash, TV only: `hitter` lunges `reach` px toward `victims` and springs back, and on impact each victim spins off
 * past the edge of the screen, away from the hitter, and the camera shakes. Nothing on the TV is tapped, so this is the
 * one helper that moves position (and angle). The end state: the hitter where it was, every victim hidden (alpha 0) in
 * its own place. `onImpact` runs at the moment of impact even when nothing moves (for the sound). Returns
 * {tween, snap()}.
 */
export function knockOut(scene, hitter, victims, {delay = 0, reach = 90, lunge = 170, fly = 560, distance = 1600, onImpact} = {}) {
    const home = {x: hitter.x, y: hitter.y};
    const homes = victims.map(v => ({x: v.x, y: v.y, angle: v.angle ?? 0}));
    const settle = () => hitter.active !== false && hitter.setPosition(home.x, home.y);
    const hide = i => victims[i].active !== false && victims[i].setPosition(homes[i].x, homes[i].y).setAngle(homes[i].angle).setAlpha(0);
    const final = () => {
        settle();
        victims.forEach((_, i) => hide(i));
    };
    const impactAt = delay + lunge;
    const atImpact = callback => (scene.time ? scene.time.delayedCall(impactAt, callback) : callback());
    if (onImpact) atImpact(onImpact);
    if (still(scene) || victims.length === 0) {
        final();
        return done;
    }

    const unit = (dx, dy) => {
        const length = Math.hypot(dx, dy);
        return length ? {x: dx / length, y: dy / length} : {x: 1, y: 0};
    };
    const centre = {x: homes.reduce((sum, h) => sum + h.x, 0) / homes.length, y: homes.reduce((sum, h) => sum + h.y, 0) / homes.length};
    const toward = unit(centre.x - home.x, centre.y - home.y);
    const hit = animate(scene, {targets: hitter, x: home.x + toward.x * reach, y: home.y + toward.y * reach, delay,
        duration: lunge, yoyo: true, ease: 'Quad.easeIn'}, {final: settle});
    const flights = victims.map((victim, i) => {
        const away = unit(homes[i].x - home.x, homes[i].y - home.y);
        return animate(scene, {
            targets: victim, x: homes[i].x + away.x * distance, y: homes[i].y + away.y * distance - 160,
            angle: homes[i].angle + (away.x >= 0 ? 540 : -540), delay: impactAt, duration: fly, ease: 'Cubic.easeOut',
        }, {final: () => hide(i)});
    });
    atImpact(() => {
        if (!still(scene)) scene.cameras?.main?.shake(220, 0.012);
    });
    return {
        tween: hit.tween,
        snap() {
            hit.snap();
            flights.forEach(flight => flight.snap());
        },
    };
}
