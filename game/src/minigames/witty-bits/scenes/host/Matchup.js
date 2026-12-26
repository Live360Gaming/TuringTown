import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX} from '../../../../core/theme.js';
import {CUES} from '../../data/cues.js';
import {cardSlots, drawAnswerCard, drawPrompt} from '../../../../core/ui/AnswerCards.js';
import {createTvChat} from '../../../../core/ui/TvChat.js';

// One prompt and its answers, with no names. Everyone who did not write them votes on their phone, and the room's chat
// runs under the cards.
export class WittyBitsHostMatchup extends HostStage {
    constructor() {
        super('WittyBitsHostMatchup');
    }

    build() {
        const {round, lastBit, index, count, prompt, answers = []} = this.session.state.data ?? {};
        this.setTitle(lastBit ? 'The Last Bit' : `Round ${round}: ${index + 1} of ${count}`);
        if (lastBit) this.setInstruction('Vote for your favorite (not your own!)');
        else this.teach(CUES.vote);

        const promptBottom = drawPrompt(this, prompt ?? '');
        const slots = cardSlots(answers.length, promptBottom + (answers.length <= 2 ? 28 : 24));
        const edges = [HEX.cyan, HEX.pink, HEX.gold, HEX.green];
        answers.forEach((answer, i) => drawAnswerCard(this, slots[i], answer, {edge: edges[i % edges.length]}));

        const cardsBottom = Math.max(promptBottom, ...slots.map(s => s.y + s.h / 2));
        const top = cardsBottom + 18;
        createTvChat(this, {x: 110, y: top, w: 1060, h: Math.min(this.narrationTop, 712) - top}, 'Chat from your phone!');

        this.followProgress();
    }
}
