import {HOST_CENTER_X, HOST_CENTER_Y, HOST_WIDTH} from '../../constants.js';
import {ensurePlaceholderImage} from '../placeholders.js';
import {TUTORIAL_ANIMATIONS} from './animations.js';
import {AUDIO_MIX, getMusic} from '../music.js';
import {getNarration} from '../narration/index.js';
import {COLORS, HEX, textStyle} from '../theme.js';
import {drawPlate} from '../ui/Plate.js';

// The caption's width, and where the step's words end: clear of the Skip button in the bottom-right corner.
const CAPTION_WIDTH = HOST_WIDTH - 440;
const WORDS_BOTTOM = 652;

/**
 * Plays a game's how-to-play on the TV, one step after another.
 *
 * A step is plain data (see a game's tutorial data file):
 *   {id, type: 'animation', title?, caption, durationMs, narration?, animation}
 *  - animation: a named animation from ./animations.js (a placeholder image is drawn if there is no such animation)
 * Every step shows its title (if any) and caption, and can play a narration sound (an audio key). A step that is
 * spoken lasts as long as its line plus a short pause, and at least `AUDIO_MIX.spokenStepMinMs` (both in core/music.js),
 * so every step is paced the same way and the voice is never cut off. `durationMs` is the step's time when its line cannot be said (none, missing, failed
 * to load, or autoplay blocked). Only one line plays at a time. The music is ducked from the first line until the tutorial
 * ends or is skipped, rather than bobbing up and down between lines.
 *
 * `onStep(index)` is called as each step starts, so the room's phones can follow along.
 * `onDone()` is called once after the last step, or when `finish()` is called to skip the rest.
 */
export class TutorialPlayer {
    constructor(scene, steps, {onStep = () => {}, onDone = () => {}} = {}) {
        this.scene = scene;
        this.steps = steps;
        this.onStep = onStep;
        this.onDone = onDone;

        this.layer = scene.add.container(0, 0);
        // The step's words sit on a dark plate, so they read over the art; narrow enough to stay clear of the Skip
        // button in the corner.
        this.plate = scene.add.graphics();
        this.title = scene.add.text(HOST_CENTER_X, 548, '', textStyle('title', {fontSize: '38px', color: COLORS.gold})).setOrigin(0.5);
        this.caption = scene.add.text(HOST_CENTER_X, 612, '', textStyle('instruction', {
            fontSize: '27px', align: 'center', wordWrap: {width: CAPTION_WIDTH, useAdvancedWrap: true},
        })).setOrigin(0.5, 0);

        // One dot per step, the current one lit.
        const gap = 26;
        this.dots = steps.map((_, i) => scene.add.circle(HOST_CENTER_X + (i - (steps.length - 1) / 2) * gap, 504, 6, HEX.border));

        this.index = -1;
        this.finished = false;
        /** The current step's timers (its minimum time, the pause after the voice, the voice's safety limit). */
        this.timers = [];
        this.stopAnimation = null;
        this.narration = null;
        /** This player's claim on the music duck, so another player letting go cannot lift it. */
        this.duckOwner = Symbol('tutorial');
    }

    start(index = 0) {
        this.play(index);
    }

    play(index) {
        if (this.finished) return;
        this.clearStep();

        if (index >= this.steps.length) {
            this.finish();
            return;
        }

        this.index = index;
        const step = this.steps[index];
        this.title.setText(step.title ?? '');
        this.caption.setText(step.caption ?? '');
        this.drawWords();
        this.dots.forEach((dot, i) => dot.setFillStyle(i === index ? HEX.cyan : i < index ? HEX.textDim : HEX.border).setScale(i === index ? 1.3 : 1));
        this.onStep(index);

        const area = {cx: HOST_CENTER_X, cy: HOST_CENTER_Y};

        // The step moves on once its visuals have had their time and its voice (if any) has finished.
        let visualsDone = false;
        let voiceDone = true;
        let said = false;
        let shortest = false;
        const advance = () => {
            if (voiceDone && (said ? shortest : visualsDone) && this.index === index) this.play(index + 1);
        };
        const visualsEnd = () => {
            visualsDone = true;
            advance();
        };

        this.showVisuals(step, area);
        this.later(step.durationMs ?? 5000, visualsEnd);
        this.later(Math.min(step.durationMs ?? 5000, AUDIO_MIX.spokenStepMinMs), () => {
            shortest = true;
            advance();
        });

        if (this.speak(step.narration, ok => {
            // A line that was said paces the step on its own (with a floor, so a short line does not flash past); the
            // visual time is only for a line that could not be.
            said = ok;
            voiceDone = true;
            advance();
        })) voiceDone = false;
    }

    /** Stacks the title over the caption, ending above the bottom row of buttons, and draws their plate. */
    drawWords() {
        const bottom = WORDS_BOTTOM;
        const hasTitle = !!this.title.text;
        const titleH = hasTitle ? this.title.height : 0;
        const top = bottom - this.caption.height - (hasTitle ? titleH + 6 : 0);
        this.title.setY(top + titleH / 2);
        this.caption.setY(top + (hasTitle ? titleH + 6 : 0));
        const w = Math.max(hasTitle ? this.title.width : 0, this.caption.width) + 60;
        this.plate.clear();
        // The top of the words' block (with the step dots above it), for screens that put more above it.
        this.wordsTop = top - 40;
        if (!this.title.text && !this.caption.text) return;
        drawPlate(this.plate, HOST_CENTER_X - w / 2, top - 12, w, bottom - top + 24, {alpha: 0.88});
        this.dots.forEach(dot => dot.setY(top - 30));
    }

    /**
     * Speaks a narration line (a key of narration/manifest.json), ducking the music. Calls `onEnd(said)` after it, with
     * `said` false when the line could not be played (missing, or autoplay blocked). Returns false (and never calls `onEnd`) if it cannot be played, so the step keeps its visual timing.
     */
    speak(key, onEnd) {
        const narration = getNarration(this.scene.game);
        if (!key || !narration.canPlay(key)) return false;

        // Held for the whole tutorial, so the music does not bob up and down between lines.
        getMusic(this.scene.game).duck(true, this.duckOwner);
        this.narration = key;
        narration.play(key).then(result => {
            // A short pause after the voice before moving on.
            if (result === 'cancelled' || this.narration !== key) return;
            this.later(AUDIO_MIX.narrationGapMs, () => onEnd(result === 'completed' || result === 'timeout'));
        });
        return true;
    }

    /** A timer that belongs to the current step and is cancelled with it. */
    later(ms, callback) {
        this.timers.push(this.scene.time.delayedCall(ms, callback));
    }

    showVisuals(step, area) {
        if (TUTORIAL_ANIMATIONS[step.animation]) {
            this.stopAnimation = TUTORIAL_ANIMATIONS[step.animation](this.scene, this.layer, area);
            return;
        }

        // An animation that does not exist (yet): show a placeholder so the step is never blank.
        const key = `tutorial_${step.id}`;
        ensurePlaceholderImage(this.scene, key, {width: 640, height: 360, label: step.id});
        this.layer.add(this.scene.add.image(area.cx, area.cy - 40, key));
    }

    /** Stops what the current step started. The music stays ducked: the next step is likely to speak too. */
    clearStep() {
        this.timers.forEach(timer => timer.remove());
        this.timers = [];
        this.stopAnimation?.();
        this.stopAnimation = null;
        if (this.narration) {
            const key = this.narration;
            this.narration = null;
            getNarration(this.scene.game).stopKey(key);
        }
        this.layer.removeAll(true);
    }

    /** Ends the tutorial now (it was skipped, or the last step ended). */
    finish() {
        if (this.finished) return;
        this.stop();
        this.onDone();
    }

    /** Stops everything without reporting the end (the scene is closing, e.g. the leader skipped from a phone). */
    destroy() {
        this.stop();
    }

    /** Stops and removes everything it drew, so the same screen can start another player (see Transition). */
    dispose() {
        this.stop();
        [this.layer, this.title, this.caption, this.plate, ...this.dots].forEach(item => item?.destroy());
    }

    // The words and their plate stay on screen until the scene moves on, so the last step can still be read.
    stop() {
        this.finished = true;
        this.clearStep();
        getMusic(this.scene.game).duck(false, this.duckOwner);
    }
}
