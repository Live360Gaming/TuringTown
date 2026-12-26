import {CHARACTER_KEYS, ROBOT_KEYS} from '../../constants.js';
import {COLORS, HEX, textStyle} from '../theme.js';
import {still} from '../ui/motion.js';

// Named animations a tutorial step can ask for (`animation: 'welcome'` in the game's tutorial data), so the data
// stays plain and the code stays here. Each one adds its objects to `layer` and returns a function that stops it
// (the TutorialPlayer then destroys the layer's objects).
//
// The robots drawn here are illustrations of "a bot", never a player's avatar, so they do not go through createAvatar.

/** Tracks the tweens and timers an animation starts, so one call stops them all. */
function runner(scene) {
    const tweens = [];
    const timers = [];
    return {
        tween(config) {
            // Under reduced motion (or off screen) nothing moves: a move that ends somewhere new jumps there.
            if (still(scene)) {
                if (!config.yoyo) jumpToEnd(config);
                return null;
            }
            const tween = scene.tweens.add(config);
            tweens.push(tween);
            return tween;
        },
        every(delay, callback) {
            timers.push(scene.time.addEvent({delay, loop: true, callback}));
        },
        after(delay, callback) {
            timers.push(scene.time.delayedCall(delay, callback));
        },
        stop() {
            timers.forEach(timer => timer.remove());
            tweens.forEach(tween => tween.remove());
        },
    };
}

// Tween settings that are not properties of the targets.
const TWEEN_KEYS = new Set(['targets', 'duration', 'delay', 'ease', 'yoyo', 'repeat', 'hold', 'repeatDelay', 'onComplete', 'onStart', 'onUpdate']);

/** Puts a tween's targets where it would have left them. */
export function jumpToEnd(config) {
    const targets = [config.targets].flat();
    for (const [key, value] of Object.entries(config)) {
        if (TWEEN_KEYS.has(key)) continue;
        const end = typeof value === 'object' && value !== null ? value.to : value;
        if (typeof end === 'number') targets.forEach(target => { target[key] = end; });
    }
    config.onComplete?.();
}

/** A sprite at (x, y), `size` px square, added to the layer. */
function sprite(scene, layer, key, x, y, size) {
    const image = scene.add.image(x, y, key).setDisplaySize(size, size);
    layer.add(image);
    return image;
}

/** A gentle up-and-down bob, offset per index so a row does not move in lockstep. */
function bob(run, target, i, height = 10) {
    run.tween({targets: target, y: target.y - height, duration: 900, ease: 'Sine.easeInOut', yoyo: true, repeat: -1, delay: i * 180});
}

export const TUTORIAL_ANIMATIONS = {
    // The cast walks on: five residents stroll in from both sides under a spotlight and wave hello, and one robot
    // peeks over their shoulders now and then (there is always one in the crowd).
    welcome(scene, layer, {cx, cy}) {
        const run = runner(scene);
        const glow = scene.add.ellipse(cx, cy + 90, 900, 120, HEX.cyan, 0.12);
        const spot = scene.add.ellipse(cx, cy - 10, 760, 300, HEX.bgDeep, 0.45);
        layer.add([spot, glow]);

        const robot = sprite(scene, layer, ROBOT_KEYS[0], cx + 40, cy + 40, 150).setAlpha(0);
        const xs = [-340, -170, 0, 170, 340];
        const cast = CHARACTER_KEYS.slice(0, 5).map((key, i) => {
            const from = xs[i] < 0 ? -760 : xs[i] > 0 ? 760 : 0;
            const face = sprite(scene, layer, key, cx + from, cy + 10, 160).setAlpha(from === 0 ? 0 : 1);
            run.tween({
                targets: face, x: cx + xs[i], alpha: 1, duration: 900, delay: 150 * Math.abs(i - 2), ease: 'Back.easeOut',
                onComplete: () => bob(run, face, i, 8),
            });
            return face;
        });

        // Every few seconds the robot rises behind the crowd, looks around, and ducks back down.
        run.every(3200, () => {
            const spotX = cx + xs[Math.floor(Math.random() * xs.length)] + 85;
            robot.setPosition(spotX, cy + 40).setAlpha(0);
            run.tween({targets: robot, y: cy - 70, alpha: 1, duration: 420, ease: 'Sine.easeOut', yoyo: true, hold: 900});
        });
        // A friendly wave, one resident at a time.
        let next = 0;
        run.every(900, () => {
            const face = cast[next++ % cast.length];
            run.tween({targets: face, angle: {from: -8, to: 8}, duration: 160, yoyo: true, repeat: 2, onComplete: () => face.setAngle(0)});
        });
        layer.bringToTop?.(cast[2]);
        return () => run.stop();
    },

    // One "resident" keeps glitching, and for a moment you can see the robot underneath.
    disguise(scene, layer, {cx, cy}) {
        const run = runner(scene);
        const human = CHARACTER_KEYS[2];
        const left = sprite(scene, layer, CHARACTER_KEYS[0], cx - 300, cy, 150);
        const right = sprite(scene, layer, CHARACTER_KEYS[4], cx + 300, cy, 150);
        const suspect = sprite(scene, layer, human, cx, cy - 10, 210);
        const mark = scene.add.text(cx, cy - 150, '?', textStyle('title', {fontSize: '64px', color: COLORS.cyan})).setOrigin(0.5).setAlpha(0);
        layer.add(mark);
        bob(run, left, 0);
        bob(run, right, 2);

        run.every(2400, () => {
            run.tween({targets: suspect, x: cx + 10, duration: 45, yoyo: true, repeat: 5, onComplete: () => suspect.setX(cx)});
            suspect.setTint(HEX.cyan);
            run.after(270, () => {
                suspect.clearTint().setTexture(ROBOT_KEYS[0]).setDisplaySize(210, 210);
                mark.setAlpha(1);
            });
            run.after(900, () => {
                suspect.setTexture(human).setDisplaySize(210, 210);
                mark.setAlpha(0);
            });
        });
        return () => run.stop();
    },
};
