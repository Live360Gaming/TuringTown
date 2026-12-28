import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX} from '../../../../core/theme.js';
import {cardSlots, drawAnswerCard, drawPrompt, rowAboveCaption} from '../../../../core/ui/AnswerCards.js';
import {popIn} from '../../../../core/ui/motion.js';
import {staggerDelays} from '../../../../core/ui/motionMath.js';
import {lineupCue} from '../../data/cues.js';
import {lineupInstruction, roundTitle, worthNow} from '../../rounds.js';

const CARD_IN_MS = 260;

// The round's answers as numbered cards with no names, the AI's among them. Every card looks and arrives the same.
// Everyone picks on their phone, and from the second round on they also chat there: the TV keeps to the answers.
// Its title counts down what a right pick still pays.
export class TuringTownHostLineup extends HostStage {
    constructor() {
        super('TuringTownHostLineup');
    }

    build() {
        const data = this.session.state.data ?? {};
        const {prompt, cards = []} = data;
        this.showWorth(this.session.msLeft());
        const cue = lineupCue(data);
        if (cue) this.teach(cue);
        else this.setInstruction(lineupInstruction(data));

        const top = drawPrompt(this, prompt ?? '') + 20;
        const slots = cardSlots(cards.length, top, {gapY: 24, rowH: rowAboveCaption(cards.length, top, cards.length <= 6 ? 190 : 150, 24)});
        const delays = staggerDelays(cards.length, {step: 90, duration: CARD_IN_MS});
        cards.forEach((card, i) => popIn(this, drawAnswerCard(this, slots[i], card, {edge: HEX.cyan}), {delay: delays[i], duration: CARD_IN_MS, from: 0.85}));
        this.followProgress();
        this.fillSilence('town_lineup', 'turing-town', {after: 13000, every: 22000});
    }

    tickTimer(ms) {
        super.tickTimer(ms);
        this.showWorth(ms);
    }

    showWorth(ms) {
        const data = this.session.state.data ?? {};
        this.setTitle(roundTitle({...data, value: worthNow(data, ms)}));
    }
}
