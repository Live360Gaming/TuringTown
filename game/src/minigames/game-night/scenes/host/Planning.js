import {HOST_CENTER_X, HOST_HEIGHT} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {fadeIn, popIn} from '../../../../core/ui/motion.js';
import {staggerDelays} from '../../../../core/ui/motionMath.js';
import {CUES} from '../../data/cues.js';
import {saboteurLine} from '../../../../core/lineup.js';

// The roster stands near the bottom, high enough that a gag's caption fits under its name tags; everything else stays
// above it.
const ROSTER_SIZE = 96;
const ROSTER_Y = HOST_HEIGHT - 188;
const ROSTER_TOP = ROSTER_Y - ROSTER_SIZE / 2 - 16;

// The night begins: the AI team picks which games are played and in what order, then shows its choice.
export class GameNightHostPlanning extends HostStage {
    constructor() {
        super('GameNightHostPlanning');
        // The night enters Planning twice (choosing, then the chosen games): one screen, so the opening gag is not cut off.
        this.spansEntries = true;
    }

    build() {
        this.setTitle('Game Night');
        this.items = [];
        // The chosen order comes in once; a later redraw of the same screen shows it as it is.
        this.revealed = false;
        this.thinking = this.platedText(HOST_CENTER_X, 280, '', textStyle('instruction', {fontSize: '34px'}), {padX: 28, padY: 12});
        this.dots = 0;
        this.time.addEvent({delay: 400, loop: true, callback: () => this.tick()});

        this.createRosterRow(ROSTER_Y, {size: ROSTER_SIZE});
        this.listen(this.session, 'state', () => this.show());
        this.show();
        // One of the town cast opens the night (unless the night's own cue is being said: a gag never cuts in).
        this.sayGag('night_start', undefined, 300);
    }

    tick() {
        if (!this.thinking.visible) return;
        this.dots = (this.dots + 1) % 4;
        // Padded with spaces so the plate keeps its width while the dots come and go.
        this.thinking.setText(`The AI is choosing tonight's games${'.'.repeat(this.dots)}${' '.repeat(3 - this.dots)}`);
    }

    show() {
        const {order = [], line} = this.session.state.data ?? {};
        this.items.forEach(item => item.destroy());
        this.items = [];

        const chosen = order.length > 0;
        this.thinking.setVisible(!chosen);
        // While the AI chooses: the night's rule, or the warning when a saboteur may be among the players (the same words
        // whether or not there really is one).
        const saboteur = saboteurLine(this.session.room);
        if (chosen) this.setInstruction('Tonight the AI wants to beat you at...');
        else if (saboteur) this.setInstruction(saboteur);
        else this.teach(CUES.sides);
        // The planning time is not worth counting down; the reveal is short.
        this.timerText.setVisible(chosen);
        if (!chosen) return;

        // The games, then the AI's line, between the header and the roster.
        const top = this.headerBottom + 18;
        const step = Math.min(84, (ROSTER_TOP - top - 110) / order.length);
        const rowH = Math.min(72, step - 10);
        const animate = !this.revealed;
        this.revealed = true;
        const delays = staggerDelays(order.length, {step: 220, duration: 300});
        order.forEach((game, i) => {
            const y = top + rowH / 2 + i * step;
            const row = [
                drawPlate(this.add.graphics(), HOST_CENTER_X - 300, y - rowH / 2, 600, rowH, {edgeAlpha: 0.9, radius: 18}),
                this.add.text(HOST_CENTER_X - 260, y, `${i + 1}`, textStyle('title', {fontSize: '34px', color: COLORS.gold})).setOrigin(0.5),
                this.add.text(HOST_CENTER_X - 220, y, game.title, textStyle('title', {fontSize: '32px'})).setOrigin(0, 0.5),
            ];
            this.items.push(...row);
            if (animate) {
                // The plate and title fade in; the number pops (one animation per object).
                fadeIn(this, [row[0], row[2]], {delay: delays[i], duration: 300});
                popIn(this, row[1], {delay: delays[i], duration: 300});
            }
        });
        const lineDelay = (delays.at(-1) ?? 0) + 400;

        if (line) {
            const quoteTop = top + order.length * step + 14;
            const quote = this.platedText(HOST_CENTER_X, 0, `"${line}"\n- the AI`, textStyle('bodyOnArt', {
                fontSize: '26px', align: 'center', color: COLORS.green, wordWrap: {width: 900, useAdvancedWrap: true},
            }), {padX: 26, padY: 12, look: {edge: HEX.green, edgeAlpha: 0.8}});
            quote.setOrigin(0.5, 0).setY(quoteTop);
            // A long line shrinks rather than run into the roster.
            for (let size = 26; quote.y + quote.height + 12 > ROSTER_TOP && size > 18; ) quote.setFontSize(size -= 2);
            this.items.push(quote);
            if (animate) fadeIn(this, quote, {delay: lineDelay, duration: 300});
        }
    }
}
