import {HostStage} from '../../../../core/stage/HostStage.js';
import {HEX} from '../../../../core/theme.js';
import {CUES} from '../../data/cues.js';
import {cardSlots, drawAnswerCard, drawPrompt, rowAboveCaption} from '../../../../core/ui/AnswerCards.js';

// One prompt and its answers, with no names. Everyone who did not write them votes on their phone, and chats there too: the
// TV keeps to the answers.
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
        const slots = answers.length <= 2
            ? cardSlots(answers.length, promptBottom + 40, {rowH: rowAboveCaption(answers.length, promptBottom + 40, 280)})
            : cardSlots(answers.length, promptBottom + 24, {gapY: 24, rowH: rowAboveCaption(answers.length, promptBottom + 24, answers.length <= 6 ? 190 : 150, 24)});
        const edges = [HEX.cyan, HEX.pink, HEX.gold, HEX.green];
        answers.forEach((answer, i) => drawAnswerCard(this, slots[i], answer, {edge: edges[i % edges.length]}));

        this.followProgress();
        // Now and then: a vote comes often, and a gag at every one would wear thin.
        this.fillSilence('matchup_vote', 'witty-bits', {after: 9000, chance: 0.5});
    }
}
