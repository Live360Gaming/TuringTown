import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX} from '../../../../core/theme.js';
import {cardSlots, drawAnswerCard, drawPrompt} from '../../../../core/ui/AnswerCards.js';
import {createTvChat} from '../../../../core/ui/TvChat.js';
import {popIn} from '../../../../core/ui/motion.js';
import {staggerDelays} from '../../../../core/ui/motionMath.js';
import {lineupCue} from '../../data/cues.js';
import {lineupInstruction, roundTitle, saidThisRound} from '../../rounds.js';

const CARD_IN_MS = 260;

// The round's answers as numbered cards with no names, the AI's among them. Every card looks and arrives the same.
// Everyone picks on their phone, and from the second round on the room's chat runs under the cards.
export class TuringTownHostLineup extends HostStage {
    constructor() {
        super('TuringTownHostLineup');
    }

    build() {
        const data = this.session.state.data ?? {};
        const {prompt, cards = [], chat} = data;
        this.setTitle(roundTitle(data));
        const cue = lineupCue(data);
        if (cue) this.teach(cue);
        else this.setInstruction(lineupInstruction(data));

        const top = drawPrompt(this, prompt ?? '') + 20;
        // Without the chat the cards have the screen to themselves.
        const slots = cardSlots(cards.length, top, chat ? {gapY: 14} : {gapY: 24, rowH: cards.length <= 6 ? 190 : 150});
        const delays = staggerDelays(cards.length, {step: 90, duration: CARD_IN_MS});
        cards.forEach((card, i) => popIn(this, drawAnswerCard(this, slots[i], card, {edge: HEX.cyan}), {delay: delays[i], duration: CARD_IN_MS, from: 0.85}));

        if (chat) {
            const y = Math.max(top, ...slots.map(slot => slot.y + slot.h / 2)) + 16;
            createTvChat(this, {x: 110, y, w: 1060, h: Math.min(this.narrationTop, 712) - y}, 'Who wrote what? Argue it out from your phone!',
                {shows: message => saidThisRound(message, this.session.state)});
        }
        this.followProgress();
    }
}
