import {HOST_CENTER_X} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';
import {formatNumber, withUnit} from '../../format.js';
import {fadeIn} from '../../../../core/ui/motion.js';
import {REVEAL_MS, staggerDelays} from '../../../../core/ui/motionMath.js';

const ROWS = 8;

// The answer, then every guess closest first, with how far off it was and what it earned.
export class CloseCallHostSpread extends HostStage {
    constructor() {
        super('CloseCallHostSpread');
    }

    build() {
        const {index = 0, count = 0, question = '', unit = '', answer, guesses = []} = this.session.state.data ?? {};
        this.setTitle(`Close Call · ${index + 1} of ${count}`);
        this.setInstruction(question);

        const top = this.headerBottom + 16;
        // The answer first, then the guesses closest first.
        fadeIn(this, this.platedText(HOST_CENTER_X, top + 34, withUnit(answer, unit), textStyle('title', {fontSize: '48px', color: COLORS.gold}),
            {padX: 36, padY: 12, look: {edge: HEX.gold, edgeAlpha: 1}}), {duration: 300});

        const rowH = 50, width = 760, x = HOST_CENTER_X - width / 2;
        const shown = guesses.slice(0, ROWS);
        const listTop = top + 96;
        if (shown.length) fadeIn(this, drawPlate(this.add.graphics(), x - 16, listTop - 10, width + 32, shown.length * rowH + 20).setDepth(1), {delay: 300});
        const delays = staggerDelays(shown.length, {start: 450, step: 120, duration: 240, budget: REVEAL_MS});
        shown.forEach((g, i) => {
            const y = listTop + i * rowH + rowH / 2;
            const color = g.points > 0 ? COLORS.green : g.value == null ? COLORS.textDim : COLORS.text;
            const style = size => textStyle('name', {fontSize: `${size}px`, color});
            fadeIn(this, [
                this.add.text(x, y, g.alias, style(28)).setOrigin(0, 0.5).setDepth(2),
                this.add.text(x + 380, y, g.value == null ? 'no guess' : formatNumber(g.value), style(28)).setOrigin(1, 0.5).setDepth(2),
                this.add.text(x + 600, y, g.off == null ? '' : g.off === 0 ? 'exact!' : `off by ${formatNumber(g.off)}`, style(22))
                    .setOrigin(1, 0.5).setDepth(2),
                this.add.text(x + width, y, g.points > 0 ? `+${g.points}` : '', style(28)).setOrigin(1, 0.5).setDepth(2),
            ], {delay: delays[i]});
        });
    }
}
