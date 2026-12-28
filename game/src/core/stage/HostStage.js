import {Scene} from 'phaser';
import {HOST_CENTER_X, HOST_HEIGHT, HOST_WIDTH} from '../../constants.js';
import {enterFixedSize, fitImageToScreen} from '../scaling.js';
import {getSession} from '../session.js';
import {attachCountdown, urgency} from '../countdown.js';
import {createAvatar} from '../characters.js';
import {listen} from './listen.js';
import {openOverlay} from './overlay.js';
import {beginVisit} from './visit.js';
import {COLORS, HEX, textStyle} from '../theme.js';
import {addNameplate} from '../ui/Nameplate.js';
import {fitOneLine} from '../ui/textFit.js';
import {plateBehind} from '../ui/Plate.js';
import {animateValue, pulse} from '../ui/motion.js';
import {getNarration, someoneSpeaks} from '../narration/index.js';
import {speechOccurrence} from '../narration/scopes.js';
import {keysIn, narrationEntry} from '../../narration/registry.js';
import {showCaption} from '../ui/Caption.js';
import {fitsIn, GagPicker, sayWhenQuiet} from '../narration/banter.js';
import {nightCues} from '../cues.js';

// One deck of gags for the whole TV, so a gag does not come back until its pool has been heard.
const gags = new GagPicker();

// Nothing fills the silence in a stage's last seconds: the timer is the drama then.
const FILL_UNTIL_MS = 10000;

// The header plate spans the TV between these x positions; the timer needs about this much room on the right.
const HEADER_LEFT = 40;
const HEADER_RIGHT = HOST_WIDTH - 40;
const TIMER_ROOM = 130;
// Under a footer button: room for the message a refused press shows (see minigames/game-night/continue.js).
const FOOTER_BELOW = 34;

/**
 * Base for a screen on the TV during a game: the fixed 16:9 canvas, background, a title, the stage countdown,
 * and ESC to leave. Subclasses fill in `build()`. The scene reads everything from `this.session`.
 */
export class HostStage extends Scene {
    create() {
        enterFixedSize(this.scale, HOST_WIDTH, HOST_HEIGHT);

        this.session = getSession(this);
        if (this.session?.role !== 'host') {
            this.scene.start('MainMenu');
            return;
        }

        // This visit's token: a reply or timer from an earlier visit must not touch this one (see isCurrent).
        this.visit = beginVisit(this);
        fitImageToScreen(this, 'background_tv');
        this.header = this.add.graphics();
        this.title = this.add.text(HOST_CENTER_X, 48, '', textStyle('title', {fontSize: '44px'})).setOrigin(0.5);
        // Inside the plate's right edge, with room to breathe.
        this.timerText = this.add.text(HEADER_RIGHT - 26, 48, '', textStyle('timer', {fontSize: '40px'})).setOrigin(1, 0.5);
        // Optional extras inside the header plate; they stay hidden unless a scene uses them.
        this.instructionText = this.add.text(HOST_CENTER_X, 100, '', textStyle('instruction', {
            align: 'center', wordWrap: {width: HEADER_RIGHT - HEADER_LEFT - 80, useAdvancedWrap: true},
        })).setOrigin(0.5, 0);
        this.headerProgressText = this.add.text(72, 34, '', textStyle('meta')).setOrigin(0, 0.5).setVisible(false);
        this.headerProgressBar = this.add.graphics();
        this.headerProgress = null;
        // The share of the bar drawn right now (it slides to the real one, see setProgress).
        this.shownProgress = 0;
        this.progressMotion = null;
        // The top of the narration caption while one is up (screens keep their content above it).
        this.narrationTop = HOST_HEIGHT;
        // Where the bottom of a town-cast gag's caption goes; a screen with a button along the bottom raises it.
        this.gagBottom = HOST_HEIGHT - 14;
        // Whether this screen says gags (UiAudit checks that their caption covers no button).
        this.saysGags = false;
        // The caption on screen now (see showLine).
        this.caption = null;
        this.drawHeader();

        attachCountdown(this, this.session, this.timerText, {onTick: ms => this.tickTimer(ms)});

        // ESC pauses the game on every screen (core/pause.js); quitting is on the pause screen.
        this.input.keyboard.on('keydown-ESC', event => event.repeat || this.pauseGame());

        this.build();
    }

    /** Create this screen's objects. */
    build() {}

    /** Pauses the game for everyone. When it cannot be paused right now, ESC still offers to quit. */
    async pauseGame() {
        const visit = this.visit;
        try {
            await this.session.setPaused(true);
        } catch {
            if (this.isCurrent(visit) && !this.session.paused) openOverlay(this, 'QuitConfirm', {inGame: true});
        }
    }

    /** Whether `visit` (this.visit when a call started) is still the screen on show. */
    isCurrent(visit) {
        return visit === this.visit && visit.live && (this.sys.isActive() || this.sys.isPaused());
    }

    /** The header title. A long one shrinks to fit between the progress bar and the timer, then ends in "…". */
    setTitle(text) {
        this.title.setData('full', text);
        this.fitTitle();
    }

    fitTitle() {
        const full = this.title.getData('full') ?? this.title.text;
        // Keep clear of the progress bar on the left and the timer on the right (the title is centred).
        const left = this.headerProgress ? 300 : HEADER_LEFT + 30;
        const right = this.timerText.visible ? HEADER_RIGHT - 26 - TIMER_ROOM : HEADER_RIGHT - 30;
        const maxWidth = 2 * Math.min(HOST_CENTER_X - left, right - HOST_CENTER_X);
        // Runs on every progress push; each size tried redraws the title, so the same text in the same room is left alone.
        const key = `${maxWidth}|${full}`;
        if (this.title.getData('fitKey') === key) return;
        this.title.setData('fitKey', key);
        // Sizes 44 down to 26 in even steps, then cut with an ellipsis.
        fitOneLine(this.title, full, maxWidth, 44, 26, 2);
    }

    /** The bottom of the header plate: content goes below this. */
    get headerBottom() {
        return 10 + this.headerHeight;
    }

    /** A line under the title telling the room what to do, e.g. "Answer the questions on your phone". */
    setInstruction(text) {
        this.instructionText.setText(text);
        this.drawHeader();
    }

    /**
     * Teaches a rule at the moment it matters (see core/cues.js): the cue's words go in the header, and are said out loud
     * the first time tonight. They stay up for the whole screen, so nothing waits for the voice.
     */
    teach(cue) {
        this.setInstruction(cue.tv);
        if (!cue.voice || nightCues().heard(cue.voice)) return;
        getNarration(this.game).play(cue.voice, {occurrence: speechOccurrence(cue.voice, this.session.state.round)})
            .then(result => {
                if (result === 'completed' || result === 'timeout') nightCues().markHeard(cue.voice);
            });
    }

    /**
     * Shows the session's progress (how many have answered or voted) now and on every update while this screen runs.
     * By default it is the header's count and bar (`setProgress`); `show(done, total)` draws it some other way.
     */
    followProgress(show = (done, total) => this.setProgress(done, total)) {
        const update = () => {
            const {done, total} = this.session.progress;
            show(done, total);
        };
        this.listen(this.session, 'progress', update);
        update();
    }

    /** "3 of 5 done" with a bar, in the header. Pass total 0 to hide it. The bar slides to its new length. */
    setProgress(done, total, {countOnly = false} = {}) {
        const was = this.headerProgress;
        this.headerProgress = total > 0 ? {done, total, countOnly} : null;
        const label = !this.headerProgress ? '' : countOnly ? `${done} done` : `${done} / ${total}`;
        this.headerProgressText.setVisible(this.headerProgress !== null).setText(label);
        const share = this.headerProgress ? Math.min(1, done / total) : 0;
        this.progressMotion?.snap();
        // A bar that just appeared starts where it is; one that moves slides there.
        if (!was || was.countOnly) this.shownProgress = share;
        else this.progressMotion = animateValue(this, this.shownProgress, share, v => {
            this.shownProgress = v;
            this.drawProgressBar();
        }, {duration: 350});
        this.drawHeader();
        this.fitTitle();
    }

    /** The dark plate behind the title, timer and instruction. It stays in the ceiling band, above the sign. */
    drawHeader() {
        // A two-line instruction makes the plate taller.
        const height = this.instructionText.text ? 84 + this.instructionText.height : 76;
        this.headerHeight = height;
        this.header.clear()
            .fillStyle(HEX.bgDeep, 0.86).fillRoundedRect(HEADER_LEFT, 10, HEADER_RIGHT - HEADER_LEFT, height, 20)
            .lineStyle(2, HEX.cyan, 0.7).strokeRoundedRect(HEADER_LEFT, 10, HEADER_RIGHT - HEADER_LEFT, height, 20);
        this.instructionText.setY(80).setVisible(this.instructionText.text !== '');

        this.drawProgressBar();
    }

    /** Only the header's progress bar, at the share shown right now. */
    drawProgressBar() {
        this.headerProgressBar.clear();
        if (this.headerProgress && !this.headerProgress.countOnly) {
            this.headerProgressBar
                .fillStyle(HEX.surfaceRaised, 1).fillRoundedRect(72, 54, 200, 10, 5)
                .fillStyle(HEX.green, 1).fillRoundedRect(72, 54, Math.max(10, 200 * this.shownProgress), 10, 5);
        }
    }

    /** Each second: the timer turns gold with 30 s left and pink with 10 s left, and pulses in the last 10 s. */
    tickTimer(ms) {
        const level = urgency(ms);
        this.timerText.setColor(level === 'urgent' ? COLORS.pink : level === 'soon' ? COLORS.gold : COLORS.text);
        if (level === 'urgent' && ms > 0) pulse(this, this.timerText, {scale: 1.15, duration: 140});
    }

    /**
     * Says a recorded line over this screen, with its words in a caption across the bottom, and the AI host's
     * `hostLine` (if any) under them in gold. The caption goes once the line ends, or after the line's length when it
     * cannot be played. A line is said once per round, however often the screen is drawn. `bottom` is where the
     * caption's plate ends (the bottom of the screen by default).
     */
    speak(key, hostLine, {bottom = HOST_HEIGHT - 14} = {}) {
        this.showLine(key, getNarration(this.game).play(key, {occurrence: speechOccurrence(key, this.session.state.round)}),
            {hostLine, bottom});
    }

    /**
     * Says one gag of a `category` (see the narration lists), only lines under `folder` (a game's audio folder) when
     * given, after `delayMs`. The town cast says it; the same gag does not come back until the rest have been heard.
     * A gag never cuts in: it waits a moment for another line to end, and is skipped when that takes too long or when no
     * line fits in what is left of the stage. Its caption ends at `gagBottom`, so a screen can keep its bottom row clear
     * (see reserveFooter).
     * `then` runs when the gag is over, or at once when it is skipped.
     */
    sayGag(category, folder, delayMs = 0, then = null) {
        const pool = keysIn(category, folder);
        if (pool.length === 0) {
            then?.();
            return;
        }
        this.saysGags = true;
        const visit = this.visit;
        this.time.delayedCall(delayMs, () => sayWhenQuiet({
            live: () => this.isCurrent(visit),
            busy: () => someoneSpeaks(this.game),
            pick: () => gags.pick(pool, key => fitsIn(narrationEntry(key).durationMs, this.session.msLeft())),
            say: key => this.showLine(key, getNarration(this.game).sayIfQuiet(key), {bottom: this.gagBottom, then}),
            skip: () => then?.(),
            later: (callback, ms) => this.time.delayedCall(ms, callback),
        }));
    }

    /**
     * Has the town cast talk while everyone is busy on their phones: a gag of `category` (as sayGag) after `after` ms of the
     * screen, then every `every` ms if given, each with a `chance`. Nothing in the last seconds of a timed stage.
     */
    fillSilence(category, folder, {after, every = null, chance = 1}) {
        const visit = this.visit;
        const next = delay => this.time.delayedCall(delay, () => {
            if (!this.isCurrent(visit)) return;
            const left = this.session.msLeft();
            if (left !== null && left < FILL_UNTIL_MS) return;
            if (Math.random() < chance) this.sayGag(category, folder);
            if (every) next(every);
        });
        next(after);
    }

    /**
     * Shows line `key`'s caption while `saying` (the narration's promise for it) runs: until the line ends, or for the
     * line's length when it could not be played. One caption at a time: a new one replaces the last.
     */
    showLine(key, saying, {hostLine = null, bottom, then = null} = {}) {
        this.caption?.destroy();
        const caption = showCaption(this, key, {hostLine, bottom});
        this.caption = caption;
        this.narrationTop = caption.top;

        const hide = () => {
            caption.destroy();
            if (this.caption !== caption) return;
            this.caption = null;
            this.narrationTop = HOST_HEIGHT;
            then?.();
        };
        saying.then(result => {
            if (!caption.active) return;
            if (result === 'missing' || result === 'blocked') this.time.delayedCall(narrationEntry(key).durationMs, hide);
            else hide();
        });
    }

    /**
     * Shows words written for this moment (not a recorded line) as the announcer's caption, after `delayMs`, for the rest of
     * the screen, so a screen that shows one says no gag over it. `onShow` runs as it comes up (to read them aloud, for one).
     */
    showWords(transcript, delayMs = 0, onShow = null) {
        const visit = this.visit;
        this.time.delayedCall(delayMs, () => {
            if (!this.isCurrent(visit)) return;
            this.caption?.destroy();
            this.caption = showCaption(this, {transcript, speaker: 'announcer'}, {bottom: this.gagBottom, fade: true});
            this.narrationTop = this.caption.top;
            onShow?.();
        });
    }

    /**
     * Keeps the bottom of the TV for a button `height` tall (and the message under it when a press is refused).
     * Returns the button's centre y; a gag's caption then ends above the button.
     */
    reserveFooter(height = 64) {
        const y = HOST_HEIGHT - FOOTER_BELOW - height / 2;
        this.gagBottom = y - height / 2 - 14;
        return y;
    }

    /**
     * A text on its own dark plate, so it reads over the busy art. The plate follows the text: it is redrawn when the
     * text, its position or its visibility changes. `look` overrides the plate (see core/ui/Plate.js).
     */
    platedText(x, y, text, style, {padX = 18, padY = 8, look = {}} = {}) {
        const plate = this.add.graphics();
        const label = this.add.text(x, y, text, style).setOrigin(0.5);
        const refresh = () => plateBehind(plate, label, {padX, padY, ...look});
        for (const name of ['setText', 'setPosition', 'setVisible', 'setFontSize', 'setOrigin', 'setY', 'setX']) {
            const original = label[name].bind(label);
            label[name] = (...args) => {
                original(...args);
                if (label.scene) refresh();
                return label;
            };
        }
        const setDepth = label.setDepth.bind(label);
        label.setDepth = d => {
            setDepth(d);
            plate.setDepth(d);
            return label;
        };
        const setAlpha = label.setAlpha.bind(label);
        label.setAlpha = a => {
            setAlpha(a);
            plate.setAlpha(a);
            return label;
        };
        label.once('destroy', () => plate.destroy());
        label.plate = plate;
        refresh();
        return label;
    }

    /**
     * Plays one of the TV's sound effects. They load with the TV's art (Host.preload), which offers no retry, so one
     * that failed to load is skipped rather than thrown on every use.
     */
    playSound(key) {
        if (this.cache.audio.exists(key)) this.sound.play(key);
    }

    /** Subscribe to an emitter for as long as this scene is running. */
    listen(emitter, event, handler) {
        listen(this, emitter, event, handler);
    }

    /**
     * A row of everyone's avatar and alias, kept up to date as players come, go or are voted out.
     * Returns a function that redraws it.
     */
    createRosterRow(y, {size = null, filter = () => true} = {}) {
        let items = [];
        let drawn = null;
        const draw = () => {
            const players = this.session.roster.filter(filter);
            // Roster events come often (presence, ready); redraw only when what the row shows has changed.
            const key = players.map(p => `${p.id}:${this.session.spriteKey(p)}:${p.alive}:${p.alias}`).join(',');
            if (key === drawn) return;
            drawn = key;
            items.forEach(item => item.destroy());
            items = [];

            const gap = Math.min(170, (HOST_WIDTH - 120) / Math.max(players.length, 1));
            const startX = HOST_CENTER_X - ((players.length - 1) * gap) / 2;

            const avatarSize = size ?? Math.min(150, gap * 0.9);
            players.forEach((player, i) => {
                const x = startX + i * gap;
                items.push(createAvatar(this, x, y, avatarSize, player, {dim: !player.alive}));
                items.push(addNameplate(this, x, y + avatarSize / 2 + 22, player, {maxWidth: gap - 8, fontSize: 20})
                    .setAlpha(player.alive ? 1 : 0.4));
            });
        };

        this.listen(this.session, 'roster', draw);
        draw();
        return draw;
    }
}
