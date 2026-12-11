import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX} from '../../../../core/theme.js';
import {cardSlots, drawAnswerCard, drawPrompt} from './cards.js';
import {createTvChat} from './chat.js';

// One prompt and its answers, with no names. Everyone who did not write them votes on their phone, and the room's chat
// runs under the cards.
export class WittyBitsHostMatchup extends HostStage {
    constructor() {
        super('WittyBitsHostMatchup');
    }

    build() {
        const {round, lastBit, index, count, prompt, answers = []} = this.session.state.data ?? {};
        this.setTitle(lastBit ? 'The Last Bit' : `Round ${round}: ${index + 1} of ${count}`);
        this.setInstruction(lastBit ? 'Vote for your favorite (not your own!)' : 'Vote for the funnier answer on your phone');

        const promptBottom = drawPrompt(this, prompt ?? '');
        const slots = cardSlots(answers.length, promptBottom + (answers.length <= 2 ? 28 : 24));
        const edges = [HEX.cyan, HEX.pink, HEX.gold, HEX.green];
        answers.forEach((answer, i) => drawAnswerCard(this, slots[i], answer, {edge: edges[i % edges.length]}));

        const cardsBottom = Math.max(promptBottom, ...slots.map(s => s.y + s.h / 2));
        const top = cardsBottom + 18;
        createTvChat(this, {x: 110, y: top, w: 1060, h: Math.min(this.narrationTop, 712) - top});

        this.listen(this.session, 'progress', () => this.showProgress());
        this.showProgress();
    }

    showProgress() {
        const {done, total} = this.session.progress;
        this.setProgress(done, total);
    }
}
